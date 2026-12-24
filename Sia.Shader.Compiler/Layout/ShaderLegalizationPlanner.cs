using Sia.Shader.Artifacts;
using Sia.Shader.Compiler.Model;
using Sia.Shader.Layout;

namespace Sia.Shader.Compiler.Legalization;

/// <summary>Supply byte sizes only for valid representations. A writable or runtime-sized buffer has no uniform form.</summary>
public readonly record struct ShaderBufferRequirement(
    string Name, ShaderVisibility Visibility, ulong? StorageBytes, ulong? UniformBytes);

public sealed class ShaderLegalizationPlanner
{
    public ShaderLegalizationPlan Resolve(
        ShaderKernel kernel,
        ShaderResourceLimits target,
        KernelAbi kernelAbi = KernelAbi.Vulkan)
        => ResolveWithLayout(kernel, target, kernelAbi).Plan;

    public (ShaderLegalizationPlan Plan, KernelAbiLayout Layout) ResolveWithLayout(
        ShaderKernel kernel,
        ShaderResourceLimits target,
        KernelAbi kernelAbi)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        ArgumentNullException.ThrowIfNull(target);
        var visibility = kernel.Stage switch {
            ShaderStage.Vertex => ShaderVisibility.Vertex,
            ShaderStage.Fragment => ShaderVisibility.Fragment,
            ShaderStage.Compute => ShaderVisibility.Compute,
            _ => throw new ArgumentOutOfRangeException(nameof(kernel))
        };
        var parameters = kernel.Parameters.ToArray();
        var layout = KernelAbiLayout.Create(parameters, kernelAbi);
        var requirements = new List<ShaderBufferRequirement>();
        var candidates = new List<(int Parameter, int Requirement, KernelParameter? Uniform)>();
        foreach (var (index, parameter) in parameters.Index()) {
            if (parameter.Kind == KernelParameterKind.UniformBuffer) {
                requirements.Add(new(parameter.Name, visibility, null, Size(parameter)));
                continue;
            }
            if (parameter.Kind is not (KernelParameterKind.ReadOnlyStorageBuffer or KernelParameterKind.StorageBuffer))
                continue;

            KernelParameter? uniform = null;
            if (parameter is { Kind: KernelParameterKind.ReadOnlyStorageBuffer, BufferLength: not null, PhysicalLayout: { } storage }) {
                uniform = parameter with {
                    Kind = KernelParameterKind.UniformBuffer,
                    PhysicalLayout = new ShaderLayoutEngine().Legalize(storage.LogicalType, ShaderAddressSpace.Uniform)
                };
            }
            candidates.Add((index, requirements.Count, uniform));
            requirements.Add(new(parameter.Name, visibility, Size(parameter), uniform == null ? null : Size(uniform)));
        }
        if (layout.PackedParameters is { } packed)
            requirements.Add(new(PackedParameters.Name, visibility, null, packed.ByteSize));

        var kinds = ResolveBuffers(requirements.ToArray(), target);
        var resources = new List<ShaderResourceLegalization>(candidates.Count);
        foreach (var (index, requirement, uniform) in candidates) {
            var original = parameters[index];
            var convert = kinds[requirement] == BindingKind.UniformBuffer;
            if (convert) parameters[index] = uniform!;
            resources.Add(new(original.Position, original.Kind, parameters[index].Kind,
                convert ? "buffer.storage_to_uniform" : "buffer.native_storage"));
        }
        return (new(kernel with { Parameters = parameters }, resources), layout);

        static ulong Size(KernelParameter parameter) =>
            checked((ulong)(parameter.PhysicalLayout?.ArrayStride ?? ShaderTypeLayout.GetArrayStride(parameter.ScalarType))
                * (ulong)(parameter.BufferLength ?? 1));
    }

    /// <summary>Plan a compute or linked vertex/fragment layout once, preserving input order.</summary>
    public static BindingKind[] ResolveBuffers(ReadOnlySpan<ShaderBufferRequirement> buffers, ShaderResourceLimits target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var initial = target.CreateBudget();
        var remaining = initial;
        var kinds = new BindingKind[buffers.Length];
        var shared = new List<int>();
        var single = new List<int>();

        // Reserve fixed ABI slots and all mandatory fallbacks before flexible resources.
        for (var i = 0; i < buffers.Length; ++i) {
            ref readonly var buffer = ref buffers[i];
            var stages = buffer.Visibility;
            if ((stages & ShaderVisibility.Compute) != 0 && stages != ShaderVisibility.Compute)
                throw new ArgumentException("A compute binding cannot belong to a render stage.", nameof(buffers));
            var probe = initial;
            var storage = buffer.StorageBytes is { } size &&
                probe.TryReserve(stages, BindingKind.StorageBuffer, size);
            var uniform = buffer.UniformBytes is { } packed &&
                probe.TryReserve(stages, BindingKind.UniformBuffer, packed);
            if (storage && uniform) {
                (stages == (ShaderVisibility.Vertex | ShaderVisibility.Fragment) ? shared : single).Add(i);
                continue;
            }
            if (storage && remaining.TryReserve(stages, BindingKind.StorageBuffer, buffer.StorageBytes!.Value))
                kinds[i] = BindingKind.StorageBuffer;
            else if (uniform && remaining.TryReserve(stages, BindingKind.UniformBuffer, buffer.UniformBytes!.Value))
                kinds[i] = BindingKind.UniformBuffer;
            else throw Unsupported(buffer);
        }

        // A shared binding needs the same representation in both stages. Fill those
        // first so independent bindings cannot consume incompatible halves of a pair.
        foreach (var index in shared.Concat(single)) {
            ref readonly var buffer = ref buffers[index];
            var first = target.PreferUniformForBoundedReadOnlyBuffers ? BindingKind.UniformBuffer : BindingKind.StorageBuffer;
            var second = first == BindingKind.StorageBuffer ? BindingKind.UniformBuffer : BindingKind.StorageBuffer;
            kinds[index] = Reserve(buffer, first) ? first : Reserve(buffer, second) ? second : throw Unsupported(buffer);
        }
        return kinds;

        bool Reserve(in ShaderBufferRequirement buffer, BindingKind kind)
            => remaining.TryReserve(buffer.Visibility, kind,
                (kind == BindingKind.StorageBuffer ? buffer.StorageBytes : buffer.UniformBytes)!.Value);

        static InvalidDataException Unsupported(in ShaderBufferRequirement buffer)
            => new($"Resource '{buffer.Name}' cannot fit the {buffer.Visibility} buffer count or binding-size limits.");
    }
}
