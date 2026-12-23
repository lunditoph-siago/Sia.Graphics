using Sia.Shader.Artifacts;
using Sia.Shader.Compiler.Hlsl;
using Sia.Shader.Compiler.Legalization;
using Sia.Shader.Compiler.Spirv;
using Sia.Shader.Compiler.Translation;
using Sia.Shader.Compiler.Translation.IR.ControlFlow;
using Sia.Shader.Compiler.Wgsl;
using Sia.Shader.Compiler.Model;
using Sia.Shader.Compiler.Translation.IR;
using Sia.Shader.Compiler.Translation.Proc;
using Sia.Shader.Layout;
using Scalar = Sia.Shader.Layout.ScalarKind;
using Target = Sia.Shader.Artifacts.ShaderTarget;

namespace Sia.Shader.Compiler;

/// <summary>A linked program. All targets use the same packed uniform ABI and logical parameter order.</summary>
public sealed class PortableProgram
{
    public sealed record Resource(string Name, BindingInfo Binding, ShaderVisibility Visibility,
        uint MinimumSize, IReadOnlyList<ComputeScalarParameter> Scalars);
    public sealed class Stage
    {
        private readonly Module _module;
        private readonly Lazy<CanonicalModule> _canonical;
        public ShaderEntry Entry { get; }

        internal Stage(ShaderEntry entry, Module module)
        {
            Entry = entry;
            _module = module;
            _canonical = new(() => CanonicalShaderPipeline.Prepare(module));
        }

        public string WriteWgsl() => WgslWriter.WriteCanonical(_canonical.Value, ShaderTarget.Default);
        public byte[] WriteSpirv() => SpirvWriter.WriteCanonical(_canonical.Value, ShaderTarget.Default, null);
        public string WriteHlsl() => HlslWriter.Write(_module);
    }

    public IReadOnlyList<Stage> Stages { get; }
    public IReadOnlyList<Resource> Resources { get; }
    public ShaderLayout Layout { get; }
    public IReadOnlyList<string> ArgumentOrder { get; }

    private PortableProgram(List<Stage> stages, List<Resource> resources, List<string> arguments)
    {
        Stages = stages.AsReadOnly();
        Resources = resources.AsReadOnly();
        ArgumentOrder = arguments.AsReadOnly();
        Layout = ShaderLayout.Create([.. resources.Select(static r => r.Binding)]);
    }

    public static PortableProgram Compile(ReadOnlyMemory<byte> assembly, ReadOnlyMemory<byte> intrinsics,
        ShaderKernel entry, ShaderKernel? fragment = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (fragment is null ? entry.Stage != ShaderStage.Compute :
            entry.Stage != ShaderStage.Vertex || fragment.Stage != ShaderStage.Fragment)
            throw new ArgumentException("Expected one compute entry or a vertex and fragment pair.");

        var resources = new List<Resource>();
        var arguments = new List<string>();
        var stages = new List<Stage>();
        Add(entry, fragment is null ? ShaderVisibility.Compute : ShaderVisibility.Vertex);
        if (fragment is not null) Add(fragment, ShaderVisibility.Fragment);
        return new(stages, resources, arguments);

        void Add(ShaderKernel kernel, ShaderVisibility visibility)
        {
            var request = new ShaderCompilationRequest(assembly, kernel.MetadataToken, intrinsics);
            var module = new ShaderCompiler().CompileModule(request, kernel);
            var function = module.Functions.Single(f => f.Stage == kernel.Stage);
            var group = kernel.WorkgroupSize;
            stages.Add(new(new(function.Name, kernel.Stage, kernel.Stage == ShaderStage.Compute
                ? new Sia.Shader.Layout.WorkgroupSize(group.X, group.Y, group.Z) : null), module));

            var abi = KernelAbiLayout.Create(kernel.Parameters, KernelAbi.WebGpu);
            var parameters = abi.GetParameters(kernel).ToArray();
            var access = kernel.Stage == ShaderStage.Compute
                ? KernelAccess.Analyze(module, allowUnused: false, includeSampledResources: true) : null;
            // Preserve parameter order independently from physical slots and the packed scalar block.
            foreach (var (parameter, slot) in parameters) {
                if ((slot.Binding != null || slot.Scalar != null) && !arguments.Contains(parameter.Name))
                    arguments.Add(parameter.Name);
            }
            foreach (var global in module.Globals.Where(g => g.Binding != null).OrderBy(g => g.Binding!.Binding).ToArray()) {
                var location = global.Binding!;
                var packed = location.Binding == abi.PackedParameters?.Binding;
                var name = packed ? "$" + kernel.Stage : parameters.Single(p => p.Slot.Binding == location.Binding).Parameter.Name;
                ComputeScalarParameter[] scalars = packed ? [.. parameters.Where(p => p.Slot.Scalar != null)
                    .Select(p => new ComputeScalarParameter(p.Parameter.Name, p.Parameter.ScalarType, p.Slot.Scalar!.Value.ByteOffset))] : [];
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
                else resources.Add(new(name, info, visibility, minSize, scalars));
                // Rebase the linked descriptor once. Writers consume this same module independently.
                var position = module.Globals.IndexOf(global);
                module.Globals[position] = global with { Binding = new(0, (uint)slot.Index) };
            }
        }
    }

    public PhysicalBinding[] GetBindings(Target target) => [.. Resources.Select(resource => {
        var info = resource.Binding;
        var register = PhysicalBinding.RegisterFor(target, info);
        return new PhysicalBinding(info.Slot, 0, (uint)info.Slot.Index, register, info.Kind, resource.MinimumSize, resource.Visibility);
    })];

    private static BindingInfo Describe(GlobalVariable global, BindingSlot slot, StorageAccess? usage,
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
                fields.Add(new(scalar.Name, scalar.Type switch {
                    ShaderScalarType.Float32 => Scalar.Float32,
                    ShaderScalarType.Int32 => Scalar.Int32,
                    ShaderScalarType.UInt32 or ShaderScalarType.Boolean => Scalar.UInt32,
                    _ => throw new NotSupportedException($"Unsupported packed scalar '{scalar.Name}'.")
                }, 1, scalar.ByteOffset));
        }
        else DescribeFields(type, "", 0, fields);
        var data = DataLayout.Create(checked((int)layout.Stride), (int)layout.Alignment, (int)layout.Stride, [.. fields]);
        var access = !storage || global.Access == StorageAccess.Read ? BindingAccess.Read
            : usage == StorageAccess.Write ? BindingAccess.Write : BindingAccess.ReadWrite;
        return new(slot, storage ? BindingKind.StorageBuffer : BindingKind.UniformBuffer, access, data);
    }

    private static void DescribeFields(ShaderType type, string path, uint offset, List<FieldLayout> fields)
    {
        switch (type) {
            case ShaderType.Structure structure:
                uint cursor = 0;
                foreach (var member in structure.Members) {
                    var layout = TypeLayout.Of(member.Type);
                    cursor = member.Offset ?? TypeLayout.RoundUp(member.Alignment ?? layout.Alignment, cursor);
                    DescribeFields(member.Type, path.Length == 0 ? member.Name : path + "." + member.Name,
                        checked(offset + cursor), fields);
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
        fields.Add(new(path.Length == 0 ? "Value" : path, kind, type is ShaderType.Vector v ? v.Size : 1, (int)offset));
    }
}
