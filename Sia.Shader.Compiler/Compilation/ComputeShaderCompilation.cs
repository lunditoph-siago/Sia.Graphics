using System.Collections.Immutable;
using Sia.Shader.Compiler.Legalization;
using Sia.Shader.Compiler.Model;
using Sia.Shader.Compiler.Spirv;
using Sia.Shader.Compiler.Translation.IR;
using Sia.Shader.Compiler.Translation.Proc;
using Sia.Shader.Compiler.Wgsl;

namespace Sia.Shader.Compiler;

public readonly record struct ComputeScalarParameter(string Name, ShaderScalarType Type, int ByteOffset);

public readonly record struct ComputeBufferParameter(
    string Name, uint Group, uint Binding, uint MinimumSize, AddressSpace Space, StorageAccess Access);

public sealed class ComputeShaderCompilation
{
    private readonly Lazy<ReadOnlyMemory<byte>> _spirv;
    private readonly Lazy<string> _wgsl;

    public string EntryPoint { get; }
    public WorkgroupSize WorkgroupSize { get; }
    public ImmutableArray<ComputeBufferParameter> Bindings { get; }
    public ImmutableArray<ComputeScalarParameter> Scalars { get; }
    public ReadOnlyMemory<byte> Spirv => _spirv.Value;
    public string Wgsl => _wgsl.Value;

    public static ComputeShaderCompilation FromWgsl(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var module = PipelineConstantResolver.Resolve(WgslReader.Parse(source), ImmutableDictionary<string, double>.Empty);
        return new(module, ShaderTarget.Default, null, null, source);
    }

    public static ComputeShaderCompilation FromModule(Module module, ShaderTarget target,
        IReadOnlyDictionary<string, double>? constants = null)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(target);
        target.ValidateStage(ShaderStage.Compute);
        var resolved = PipelineConstantResolver.Resolve(module, constants ?? ImmutableDictionary<string, double>.Empty);
        return new(resolved, target, null, null);
    }

    internal ComputeShaderCompilation(Module module, ShaderTarget target, ShaderKernel? kernel,
        KernelAbiLayout? layout, string? source = null)
    {
        Dictionary<uint, string>? names = null;
        if (layout is not null && kernel is not null) {
            names = [];
            var scalars = ImmutableArray.CreateBuilder<ComputeScalarParameter>();
            foreach (var (parameter, slot) in layout.GetParameters(kernel)) {
                if (slot.Binding is { } binding)
                    names.Add((uint)binding, parameter.Name);
                if (slot.Scalar is { } scalar)
                    scalars.Add(new(parameter.Name, parameter.ScalarType, scalar.ByteOffset));
            }
            if (layout.PackedParameters is { } packed)
                names.Add((uint)packed.Binding, PackedParameters.Name);
            Scalars = scalars.ToImmutable();
        }
        else Scalars = [];

        if (module.Globals.Any(g => g.Space == AddressSpace.Immediate))
            throw new NotSupportedException("Compute scalars require a packed uniform buffer.");
        var access = KernelAccess.Analyze(module);
        var bindings = ImmutableArray.CreateBuilder<ComputeBufferParameter>(access.Count);
        foreach (var global in module.Globals) {
            if (global.Binding is not { } slot) continue;
            var name = global.Name;
            if (names is not null && (slot.Group != 0 || !names.TryGetValue(slot.Binding, out name)))
                throw new NotSupportedException($"Unknown resource binding {slot}.");
            bindings.Add(new(name, slot.Group, slot.Binding, TypeLayout.Of(global.Type).Size,
                global.Space, access[slot]));
        }
        if (names is not null && bindings.Count != names.Count)
            throw new InvalidDataException("Kernel layout does not match the emitted buffer bindings.");
        bindings.Sort(static (a, b) => a.Group == b.Group ? a.Binding.CompareTo(b.Binding) : a.Group.CompareTo(b.Group));
        Bindings = bindings.MoveToImmutable();
        var entry = module.Functions.Single(f => f.Stage == ShaderStage.Compute);
        EntryPoint = entry.Name;
        WorkgroupSize = new(Dimension(0), Dimension(1), Dimension(2));
        _spirv = new(() => SpirvWriter.Write(module, target));
        _wgsl = new(() => source ?? WgslWriter.Write(module, target));

        uint Dimension(int index) => entry.WorkgroupSize[index] switch {
            Expression.Literal { Value: uint size } when size != 0 => size,
            Expression.Literal { Value: int size } when size > 0 => (uint)size,
            _ => throw new InvalidDataException("Expected a positive workgroup size.")
        };
    }
}
