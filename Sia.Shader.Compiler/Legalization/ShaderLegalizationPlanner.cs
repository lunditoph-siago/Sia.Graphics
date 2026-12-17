using Sia.Shader.Compiler.Model;

namespace Sia.Shader.Compiler.Legalization;

public sealed class ShaderLegalizationPlanner
{
    public ShaderLegalizationPlan Resolve(
        ShaderKernel kernel,
        ShaderResourceLimits target,
        KernelAbi kernelAbi = KernelAbi.Vulkan)
        => ResolveWithLayout(kernel, target, kernelAbi).Plan;

    internal (ShaderLegalizationPlan Plan, KernelAbiLayout Layout) ResolveWithLayout(
        ShaderKernel kernel,
        ShaderResourceLimits target,
        KernelAbi kernelAbi)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        ArgumentNullException.ThrowIfNull(target);
        target.Validate();

        var parameters = kernel.Parameters.ToArray();
        var storageLimit = target.GetStorageBufferLimit(kernel.Stage);
        var uniformCount = 0;
        foreach (var parameter in parameters) {
            if (parameter.Kind != KernelParameterKind.UniformBuffer) {
                continue;
            }
            if (GetMinimumBindingSize(parameter) > target.MaxUniformBufferBindingSize) {
                throw new InvalidDataException(
                    $"Resource '{parameter.Name}' exceeds the target uniform-buffer binding size.");
            }
            uniformCount++;
        }
        var layout = KernelAbiLayout.Create(parameters, kernelAbi);
        if (layout.PackedParameters is { } packed) {
            if (packed.ByteSize > target.MaxUniformBufferBindingSize) {
                throw new InvalidDataException(
                    $"Resource '{PackedParameters.Name}' exceeds the target uniform-buffer binding size.");
            }
            uniformCount++;
        }
        if (uniformCount > target.MaxUniformBuffersPerShaderStage) {
            throw new InvalidDataException(
                "The target profile cannot provide the required uniform-buffer bindings.");
        }
        var resources = new List<ShaderResourceLegalization>();
        var uniformCandidates = new Dictionary<int, KernelParameter>();
        foreach (var parameter in parameters) {
            if (parameter.Kind == KernelParameterKind.ReadOnlyStorageBuffer &&
                TryCreateUniformParameter(parameter, target, out var uniformParameter)) {
                uniformCandidates.Add(parameter.Position, uniformParameter);
            }
        }

        var mandatoryStorageCount = parameters.Count(parameter =>
            parameter.Kind is (
                KernelParameterKind.ReadOnlyStorageBuffer or
                KernelParameterKind.StorageBuffer) &&
                !uniformCandidates.ContainsKey(parameter.Position));
        if (mandatoryStorageCount > storageLimit) {
            throw new InvalidDataException(
                "The target profile cannot provide the required storage-buffer bindings.");
        }

        var mandatoryUniformRemaining = parameters.Count(parameter =>
            uniformCandidates.ContainsKey(parameter.Position) &&
            (storageLimit == 0 || GetMinimumBindingSize(parameter) > target.MaxStorageBufferBindingSize));
        if (mandatoryUniformRemaining > target.MaxUniformBuffersPerShaderStage - uniformCount) {
            throw new InvalidDataException(
                "The target profile cannot provide the required uniform-buffer fallbacks.");
        }

        var storageCount = 0;
        var mandatoryStorageRemaining = mandatoryStorageCount;
        for (var index = 0; index < parameters.Length; index++) {
            var parameter = parameters[index];
            if (parameter.Kind is not (
                KernelParameterKind.ReadOnlyStorageBuffer or
                KernelParameterKind.StorageBuffer)) {
                continue;
            }

            var hasUniformFallback = uniformCandidates.TryGetValue(
                parameter.Position,
                out var uniformParameter);
            if (!hasUniformFallback) {
                mandatoryStorageRemaining--;
            }
            var requiresUniform = hasUniformFallback &&
                (storageLimit == 0 || GetMinimumBindingSize(parameter) > target.MaxStorageBufferBindingSize);
            if (requiresUniform) {
                mandatoryUniformRemaining--;
            }
            var storageSlotAvailable = hasUniformFallback
                ? storageCount + mandatoryStorageRemaining < storageLimit
                : storageCount < storageLimit;
            var storageAvailable = storageSlotAvailable &&
                GetMinimumBindingSize(parameter) <= target.MaxStorageBufferBindingSize;
            var uniformAvailable = hasUniformFallback &&
                uniformCount + mandatoryUniformRemaining < target.MaxUniformBuffersPerShaderStage;
            var useUniform = hasUniformFallback &&
                (target.PreferUniformForBoundedReadOnlyBuffers && uniformAvailable || !storageAvailable);
            if (useUniform) {
                if (!uniformAvailable) {
                    throw new InvalidDataException(
                        $"Resource '{parameter.Name}' exceeds the target uniform-buffer count.");
                }
                parameters[index] = uniformParameter!;
                uniformCount++;
                resources.Add(new ShaderResourceLegalization(
                    parameter.Position,
                    parameter.Kind,
                    KernelParameterKind.UniformBuffer,
                    "buffer.storage_to_uniform"));
                continue;
            }

            if (!storageAvailable) {
                throw new InvalidDataException(
                    $"Resource '{parameter.Name}' cannot be represented by the target profile.");
            }
            storageCount++;
            resources.Add(new ShaderResourceLegalization(
                parameter.Position,
                parameter.Kind,
                parameter.Kind,
                "buffer.native_storage"));
        }

        return (new(kernel with { Parameters = parameters }, resources), layout);
    }

    private static bool TryCreateUniformParameter(
        KernelParameter parameter,
        ShaderResourceLimits target,
        out KernelParameter uniformParameter)
    {
        uniformParameter = null!;
        if (parameter.BufferLength is not { } length ||
            parameter.PhysicalLayout is not { } storageLayout) {
            return false;
        }
        var uniformLayout = new ShaderLayoutEngine().Legalize(
            storageLayout.LogicalType,
            ShaderAddressSpace.Uniform);
        var bindingSize = checked((ulong)uniformLayout.ArrayStride * (ulong)length);
        if (bindingSize > target.MaxUniformBufferBindingSize) {
            return false;
        }
        uniformParameter = parameter with {
            Kind = KernelParameterKind.UniformBuffer,
            PhysicalLayout = uniformLayout
        };
        return true;
    }

    private static ulong GetMinimumBindingSize(KernelParameter parameter) =>
        checked((ulong)(parameter.PhysicalLayout?.ArrayStride ??
            ShaderTypeLayout.GetArrayStride(parameter.ScalarType)) * (ulong)(parameter.BufferLength ?? 1));
}
