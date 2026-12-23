using System.Collections.Frozen;
using Sia.Shader.Layout;

namespace Sia.WebGPU;

public sealed class GpuDeviceCapabilitySnapshot
{
    public IReadOnlyDictionary<string, CapabilityValue> Values { get; }

    private GpuDeviceCapabilitySnapshot(Dictionary<string, CapabilityValue> values)
    {
        Values = values.ToFrozenDictionary(StringComparer.Ordinal);
    }

    public IReadOnlyDictionary<string, CapabilityValue> GetSymbols() => GpuCapabilityCatalog.Standard.GetSymbols(Values);

    public static unsafe GpuDeviceCapabilitySnapshot Query(WgpuHandle<WGPUDevice> device)
    {
        var limits = Wgpu.GetLimits(device, out var stageLimits);
        var features = WGPUSupportedFeatures.Default;
        WgpuUnsafe.wgpuDeviceGetFeatures((WGPUDevice*)device.DangerousGetHandle(), &features);
        try {
            var enabled = new HashSet<WGPUFeatureName>();
            for (nuint index = 0; index < features.FeatureCount; index++) {
                enabled.Add(features.Features[index]);
            }
            return FromReportedValues(enabled, in limits, stageLimits);
        }
        finally {
            WgpuUnsafe.wgpuSupportedFeaturesFreeMembers(features);
        }
    }

    public static GpuDeviceCapabilitySnapshot FromReportedValues(
        IReadOnlySet<WGPUFeatureName> enabledFeatures, in WGPULimits limits,
        WGPUCompatibilityModeLimits? stageLimits = null)
    {
        ArgumentNullException.ThrowIfNull(enabledFeatures);
        var values = new Dictionary<string, CapabilityValue>(StringComparer.Ordinal);
        foreach (var definition in GpuCapabilityCatalog.Standard.Definitions.Values) {
            if (definition.ShaderSymbol is null) {
                continue;
            }
            var value = CapabilityValue.Unknown(definition.ValueKind);
            if (definition.Kind == GpuCapabilityKind.DeviceFeature &&
                definition.CMember is { } member &&
                Enum.TryParse<WGPUFeatureName>(member["WGPUFeatureName_".Length..], out var feature)) {
                value = feature == WGPUFeatureName.CoreFeaturesAndLimits && !enabledFeatures.Contains(feature)
                    ? CapabilityValue.Unknown(CapabilityValueKind.Boolean)
                    : CapabilityValue.Boolean(enabledFeatures.Contains(feature));
            }
            else if (definition.Kind == GpuCapabilityKind.Limit) {
                value = ReadLimit(definition.CMember, in limits, definition.ValueKind);
                if (!value.IsKnown && stageLimits is { } reported) {
                    var stageValue = definition.CMember switch {
                        "maxStorageBuffersInVertexStage" => reported.MaxStorageBuffersInVertexStage,
                        "maxStorageBuffersInFragmentStage" => reported.MaxStorageBuffersInFragmentStage,
                        "maxStorageTexturesInVertexStage" => reported.MaxStorageTexturesInVertexStage,
                        "maxStorageTexturesInFragmentStage" => reported.MaxStorageTexturesInFragmentStage,
                        _ => uint.MaxValue
                    };
                    if (stageValue != uint.MaxValue) {
                        value = CapabilityValue.UInt32(stageValue);
                    }
                }
            }
            values.Add(definition.Id, value);
        }
        return new GpuDeviceCapabilitySnapshot(values);
    }

    private static CapabilityValue ReadLimit(string? member, in WGPULimits limits, CapabilityValueKind kind)
    {
        var value = member switch {
            "maxTextureDimension1D" => CapabilityValue.UInt32(limits.MaxTextureDimension1D),
            "maxTextureDimension2D" => CapabilityValue.UInt32(limits.MaxTextureDimension2D),
            "maxTextureDimension3D" => CapabilityValue.UInt32(limits.MaxTextureDimension3D),
            "maxTextureArrayLayers" => CapabilityValue.UInt32(limits.MaxTextureArrayLayers),
            "maxBindGroups" => CapabilityValue.UInt32(limits.MaxBindGroups),
            "maxBindGroupsPlusVertexBuffers" => CapabilityValue.UInt32(limits.MaxBindGroupsPlusVertexBuffers),
            "maxBindingsPerBindGroup" => CapabilityValue.UInt32(limits.MaxBindingsPerBindGroup),
            "maxDynamicUniformBuffersPerPipelineLayout" => CapabilityValue.UInt32(limits.MaxDynamicUniformBuffersPerPipelineLayout),
            "maxDynamicStorageBuffersPerPipelineLayout" => CapabilityValue.UInt32(limits.MaxDynamicStorageBuffersPerPipelineLayout),
            "maxSampledTexturesPerShaderStage" => CapabilityValue.UInt32(limits.MaxSampledTexturesPerShaderStage),
            "maxSamplersPerShaderStage" => CapabilityValue.UInt32(limits.MaxSamplersPerShaderStage),
            "maxStorageBuffersPerShaderStage" => CapabilityValue.UInt32(limits.MaxStorageBuffersPerShaderStage),
            "maxStorageTexturesPerShaderStage" => CapabilityValue.UInt32(limits.MaxStorageTexturesPerShaderStage),
            "maxUniformBuffersPerShaderStage" => CapabilityValue.UInt32(limits.MaxUniformBuffersPerShaderStage),
            "maxUniformBufferBindingSize" => CapabilityValue.UInt64(limits.MaxUniformBufferBindingSize),
            "maxStorageBufferBindingSize" => CapabilityValue.UInt64(limits.MaxStorageBufferBindingSize),
            "minUniformBufferOffsetAlignment" => CapabilityValue.UInt32(limits.MinUniformBufferOffsetAlignment),
            "minStorageBufferOffsetAlignment" => CapabilityValue.UInt32(limits.MinStorageBufferOffsetAlignment),
            "maxVertexBuffers" => CapabilityValue.UInt32(limits.MaxVertexBuffers),
            "maxBufferSize" => CapabilityValue.UInt64(limits.MaxBufferSize),
            "maxVertexAttributes" => CapabilityValue.UInt32(limits.MaxVertexAttributes),
            "maxVertexBufferArrayStride" => CapabilityValue.UInt32(limits.MaxVertexBufferArrayStride),
            "maxInterStageShaderVariables" => CapabilityValue.UInt32(limits.MaxInterStageShaderVariables),
            "maxColorAttachments" => CapabilityValue.UInt32(limits.MaxColorAttachments),
            "maxColorAttachmentBytesPerSample" => CapabilityValue.UInt32(limits.MaxColorAttachmentBytesPerSample),
            "maxComputeWorkgroupStorageSize" => CapabilityValue.UInt32(limits.MaxComputeWorkgroupStorageSize),
            "maxComputeInvocationsPerWorkgroup" => CapabilityValue.UInt32(limits.MaxComputeInvocationsPerWorkgroup),
            "maxComputeWorkgroupSizeX" => CapabilityValue.UInt32(limits.MaxComputeWorkgroupSizeX),
            "maxComputeWorkgroupSizeY" => CapabilityValue.UInt32(limits.MaxComputeWorkgroupSizeY),
            "maxComputeWorkgroupSizeZ" => CapabilityValue.UInt32(limits.MaxComputeWorkgroupSizeZ),
            "maxComputeWorkgroupsPerDimension" => CapabilityValue.UInt32(limits.MaxComputeWorkgroupsPerDimension),
            "maxImmediateSize" => CapabilityValue.UInt32(limits.MaxImmediateSize),
            _ => CapabilityValue.Unknown(kind)
        };
        return value == CapabilityValue.UInt32(uint.MaxValue) || value == CapabilityValue.UInt64(ulong.MaxValue)
            ? CapabilityValue.Unknown(kind) : value;
    }
}
