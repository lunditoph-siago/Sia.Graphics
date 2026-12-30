using Sia.Shader.Artifacts;
using Sia.Shader.Compiler.Legalization;
using Sia.Shader.Compiler.Model;
using Sia.Shader.Compiler.Translation.IR;
using Sia.Shader.Compiler.Translation.Legalization;
using Sia.Shader.Compiler.Translation.Proc;
using Sia.Shader.Layout;
using Resource = Sia.Shader.Compiler.PortableProgram.Resource;
using Scalar = Sia.Shader.Layout.ScalarKind;

namespace Sia.Shader.Compiler;

public sealed class ProgramLinker(
    ReadOnlyMemory<byte> assembly,
    ReadOnlyMemory<byte> intrinsics = default)
{
    private readonly Dictionary<ShaderKernel, LoweredStage> _stages = [];
    private readonly CompilationSession? _session;

    public ProgramLinker(CompilationSession session)
        : this(
            (session ?? throw new ArgumentNullException(nameof(session))).AssemblyImage,
            session.IntrinsicImage)
    {
        session.ThrowIfDisposed();
        _session = session;
    }

    private sealed record LoweredStage(
        ShaderKernel Kernel,
        KernelAbiLayout Layout,
        Module Module,
        ShaderFunction Function);

    private LoweredStage Lower(ShaderKernel kernel)
    {
        if (_stages.TryGetValue(kernel, out var stage)) return stage;
        var request = new ShaderCompilationRequest(assembly, kernel.MetadataToken, intrinsics);
        var entry = ShaderIdentifiers.IsWgslReserved(kernel.Name)
            ? kernel with { Name = ShaderIdentifiers.FromExternalName(kernel.Name) }
            : kernel;
        var (canonical, _, layout) = ShaderCompiler.Prepare(request, entry, _session);
        var module = StructuredModuleLowering.Run(canonical);
        stage = new(kernel, layout, module, module.Functions.Single(f => f.Stage == kernel.Stage));
        _stages.Add(kernel, stage);
        return stage;
    }

    public PortableProgram Link(ShaderKernel entry, ShaderKernel? fragment = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        _session?.ThrowIfDisposed();
        if (fragment is null ? entry.Stage != ShaderStage.Compute :
            entry.Stage != ShaderStage.Vertex || fragment.Stage != ShaderStage.Fragment)
            throw new ArgumentException("Expected one compute entry or a vertex and fragment pair.");

        var first = Lower(entry);
        var second = fragment == null ? null : Lower(fragment);
        var inputs = second == null ? null : LinkInterface(first, second);

        var resources = new List<Resource>();
        var arguments = new List<KernelParameter>();
        var stages = new List<PortableProgram.Stage>();
        Add(first, second == null ? ShaderVisibility.Compute : ShaderVisibility.Vertex);
        if (second != null) Add(second, ShaderVisibility.Fragment);
        return new(stages, resources, arguments);

        void Add(LoweredStage stage, ShaderVisibility visibility)
        {
            var (kernel, abi, source, function) = stage;
            // Each pairing owns its binding map. Only global declarations are rebased.
            var module = source.WithFunctions(source.Functions);
            var group = kernel.WorkgroupSize;
            var shaderEntry = new ShaderEntry(
                function.Name,
                kernel.Stage,
                kernel.Stage == ShaderStage.Compute
                    ? new Sia.Shader.Layout.WorkgroupSize(group.X, group.Y, group.Z)
                    : null);
            stages.Add(new(shaderEntry, module, kernel.Stage == ShaderStage.Vertex ? inputs : null));

            var parameters = abi.GetParameters(kernel).ToArray();
            var access = kernel.Stage == ShaderStage.Compute
                ? KernelAccess.Analyze(module, includeSampledResources: true)
                : null;
            foreach (var (parameter, slot) in parameters) {
                if (slot.Binding == null && slot.Scalar == null) continue;
                var previous = arguments.Find(p => p.Name == parameter.Name);
                if (previous == null) arguments.Add(parameter);
                else if (previous.Kind != parameter.Kind || previous.ScalarType != parameter.ScalarType
                    || previous.EnumType != parameter.EnumType
                    || previous.PhysicalLayout?.LogicalType.Name != parameter.PhysicalLayout?.LogicalType.Name)
                    throw new InvalidDataException($"Incompatible stage declarations for '{parameter.Name}'.");
            }
            foreach (var global in module.Globals.Where(g => g.Binding != null).OrderBy(g => g.Binding!.Binding).ToArray()) {
                var location = global.Binding!;
                var packed = location.Binding == abi.PackedParameters?.Binding;
                var name = packed ? "$" + kernel.Stage : parameters.Single(p => p.Slot.Binding == location.Binding).Parameter.Name;
                ComputeScalarParameter[] scalars = packed ? [.. abi.Scalars] : [];
                var index = resources.FindIndex(r => r.Name == name);
                var slot = new BindingSlot(index < 0 ? resources.Count : index);
                var info = Describe(global, slot, access?.GetValueOrDefault(location), scalars);
                var minSize = info.Data == null ? 0u : TypeLayout.Of(global.Type).Size;
                if (index >= 0) {
                    var existing = resources[index];
                    if (existing.Binding.Kind != info.Kind || existing.Binding.Access != info.Access
                        || !(existing.Binding.Data?.Matches(info.Data!) ?? info.Data == null))
                        throw new InvalidDataException($"Incompatible stage declarations for '{name}'.");
                    resources[index] = existing with {
                        Visibility = existing.Visibility | visibility,
                        MinimumSize = Math.Max(existing.MinimumSize, minSize)
                    };
                }
                else resources.Add(new(name, info, visibility, minSize, Array.AsReadOnly(scalars)));
                var position = module.Globals.IndexOf(global);
                module.Globals[position] = global with { Binding = new(0, (uint)slot.Index) };
            }
        }
    }

    private static List<IoBinding> LinkInterface(LoweredStage vertex, LoweredStage fragment)
    {
        var inputs = new List<IoBinding>();
        var outputs = Fields(vertex.Function.ReturnType, vertex.Function.ReturnBinding)
            .Where(field => field.Binding.Location != null)
            .ToDictionary(field => field.Binding.Location!.Value);
        var vertexLayout = vertex.Kernel.ReturnLayout;
        var fragmentLayout = fragment.Kernel.Parameters.FirstOrDefault(p => p.StageIoLayout != null)?.StageIoLayout;
        foreach (var argument in fragment.Function.Arguments) {
            foreach (var (type, input) in Fields(argument.Type, argument.Binding)) {
                inputs.Add(input);
                if (input.Location is not uint location) continue;
                if (!outputs.TryGetValue(location, out var output))
                    throw Error(location, "missing vertex output");
                if (type != output.Type)
                    throw Error(location, $"type mismatch ({output.Type} vs {type})");
                var producer = vertexLayout?.Fields.FirstOrDefault(f => f.Location == location)?.EnumType;
                var consumer = fragmentLayout?.Fields.FirstOrDefault(f => f.Location == location)?.EnumType;
                if (producer != consumer)
                    throw Error(location, $"enum mismatch ({producer ?? "scalar"} vs {consumer ?? "scalar"})");
                if ((input.Interpolation ?? "perspective") != (output.Binding.Interpolation ?? "perspective")
                    || (input.Sampling ?? "center") != (output.Binding.Sampling ?? "center"))
                    throw Error(location, "interpolation mismatch");
            }
        }
        return inputs;

        InvalidDataException Error(uint location, string message)
            => new($"{vertex.Kernel.QualifiedName} -> {fragment.Kernel.QualifiedName} at location {location}: {message}.");

        static IEnumerable<(ShaderType Type, IoBinding Binding)> Fields(
            ShaderType type,
            IoBinding? binding)
        {
            if (binding != null) yield return (type, binding);
            if (type is not ShaderType.Structure structure) yield break;
            foreach (var member in structure.Members) {
                if (member.Binding != null) yield return (member.Type, member.Binding);
            }
        }
    }

    private static BindingInfo Describe(
        GlobalVariable global,
        BindingSlot slot,
        StorageAccess? usage,
        ComputeScalarParameter[] scalars)
    {
        if (global.Type is ShaderType.Sampler { Comparison: false })
            return new(slot, BindingKind.Sampler, BindingAccess.Read, null);
        if (global.Type is ShaderType.Image {
            Dimension: ImageDimension.D2, Arrayed: false, Multisampled: false,
            Depth: false, StorageFormat: null
        })
            return new(slot, BindingKind.Texture2D, BindingAccess.Read, null);
        var storage = global.Space == AddressSpace.Storage;
        if (!storage && global.Space != AddressSpace.Uniform)
            throw new NotSupportedException($"Unsupported portable resource '{global.Name}'.");
        var type = global.Type;
        if (storage && type is ShaderType.Structure { Members: [{ Type: ShaderType.Array array }] })
            type = array.Element;
        var layout = TypeLayout.Of(type);
        var fields = new List<FieldLayout>();
        if (scalars.Length != 0) {
            foreach (var scalar in scalars)
                fields.Add(new(
                    scalar.Name,
                    scalar.Type switch {
                        ShaderScalarType.Float32 => Scalar.Float32,
                        ShaderScalarType.Int32 => Scalar.Int32,
                        ShaderScalarType.UInt32 or ShaderScalarType.Boolean => Scalar.UInt32,
                        _ => throw new NotSupportedException($"Unsupported packed scalar '{scalar.Name}'.")
                    },
                    1,
                    scalar.ByteOffset));
        }
        else DescribeFields(type, "", 0, fields);
        var data = DataLayout.Create(
            checked((int)layout.Stride),
            (int)layout.Alignment,
            (int)layout.Stride,
            [.. fields]);
        var access = !storage || global.Access == StorageAccess.Read ? BindingAccess.Read
            : usage == StorageAccess.Write ? BindingAccess.Write : BindingAccess.ReadWrite;
        return new(slot, storage ? BindingKind.StorageBuffer : BindingKind.UniformBuffer, access, data);
    }

    private static void DescribeFields(
        ShaderType type,
        string path,
        uint offset,
        List<FieldLayout> fields)
    {
        switch (type) {
            case ShaderType.Structure structure:
                uint cursor = 0;
                foreach (var member in structure.Members) {
                    var layout = TypeLayout.Of(member.Type);
                    cursor = member.Offset ?? TypeLayout.RoundUp(member.Alignment ?? layout.Alignment, cursor);
                    DescribeFields(
                        member.Type,
                        path.Length == 0 ? member.Name : path + "." + member.Name,
                        checked(offset + cursor),
                        fields);
                    cursor = checked(cursor + (member.Size ?? layout.Size));
                }
                return;
            case ShaderType.Array { Length: { } length } array:
                var stride = array.Stride ?? TypeLayout.Of(array.Element).Stride;
                for (uint i = 0; i < length; i++)
                    DescribeFields(array.Element, $"{path}_{i}", checked(offset + stride * i), fields);
                return;
        }
        var scalar = type switch {
            ShaderType.Vector vector => vector.Component,
            ShaderType.Scalar value => value,
            ShaderType.Atomic atomic => atomic.Component,
            _ => throw new NotSupportedException($"Cannot pack '{path}' of type {type}.")
        };
        var kind = scalar == ShaderType.F32 ? Scalar.Float32 : scalar == ShaderType.I32 ? Scalar.Int32
            : scalar == ShaderType.U32 ? Scalar.UInt32 : throw new NotSupportedException($"Unsupported scalar {scalar}.");
        fields.Add(new(
            path.Length == 0 ? "Value" : path,
            kind,
            type is ShaderType.Vector v ? v.Size : 1,
            (int)offset));
    }
}
