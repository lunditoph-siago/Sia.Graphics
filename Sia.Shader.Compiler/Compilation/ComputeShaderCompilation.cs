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

    public static ComputeShaderCompilation FromModule(Module module, ShaderTarget target,
        IReadOnlyDictionary<string, double>? constants = null)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(target);
        target.ValidateStage(ShaderStage.Compute);
        var resolved = PipelineConstantResolver.Resolve(module, constants ?? ImmutableDictionary<string, double>.Empty);
        return new(resolved, target, null, null);
    }

    internal ComputeShaderCompilation(Module module, ShaderTarget target, ShaderKernel? kernel, KernelAbiLayout? layout,
        uint? frameBinding = null)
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
            if (frameBinding is { } frame)
                names.Add(frame, "sia.frame");
            Scalars = scalars.ToImmutable();
        }
        else Scalars = [];

        if (module.Globals.Any(g => g.Space == AddressSpace.Immediate))
            throw new NotSupportedException("Compute scalars require a packed uniform buffer.");
        var access = KernelAccess.Analyze(module, allowUnused: frameBinding.HasValue);
        if (frameBinding is { } slotIndex) {
            if (!access.TryGetValue(new(0, slotIndex), out var usage) || usage == StorageAccess.None)
                throw new InvalidDataException("A coroutine stage has no frame access.");
            module.Globals.RemoveAll(g => g.Binding is { } slot && access[slot] == StorageAccess.None);
            if (module.Globals.Count(g => g.Space == AddressSpace.Storage) >
                target.ResourceLimits.GetStorageBufferLimit(ShaderStage.Compute))
                throw new NotSupportedException("The coroutine frame exceeds the target storage buffer count.");
        }
        var bindings = ImmutableArray.CreateBuilder<ComputeBufferParameter>(
            frameBinding.HasValue ? module.Globals.Count(g => g.Binding is not null) : access.Count);
        foreach (var global in module.Globals) {
            if (global.Binding is not { } slot) continue;
            var name = global.Name;
            if (names is not null && (slot.Group != 0 || !names.TryGetValue(slot.Binding, out name)))
                throw new NotSupportedException($"Unknown resource binding {slot}.");
            bindings.Add(new(name, slot.Group, slot.Binding, TypeLayout.Of(global.Type).Size,
                global.Space, access[slot]));
        }
        if (frameBinding is null && names is not null && bindings.Count != names.Count)
            throw new InvalidDataException("Kernel layout does not match the emitted buffer bindings.");
        bindings.Sort(static (a, b) => a.Group == b.Group ? a.Binding.CompareTo(b.Binding) : a.Group.CompareTo(b.Group));
        Bindings = bindings.MoveToImmutable();
        var entry = module.Functions.Single(f => f.Stage == ShaderStage.Compute);
        EntryPoint = entry.Name;
        WorkgroupSize = new(Dimension(0), Dimension(1), Dimension(2));
        _spirv = new(() => SpirvWriter.Write(module, target));
        _wgsl = new(() => WgslWriter.Write(module, target));

        uint Dimension(int index) => entry.WorkgroupSize[index] switch {
            Expression.Literal { Value: uint size } when size != 0 => size,
            Expression.Literal { Value: int size } when size > 0 => (uint)size,
            _ => throw new InvalidDataException("Expected a positive workgroup size.")
        };
    }
}
