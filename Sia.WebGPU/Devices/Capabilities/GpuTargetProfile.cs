using Sia.Shader.Layout;

namespace Sia.WebGPU;

public sealed record GpuTargetProfile(
    ShaderLimits ShaderLimits,
    uint MaxVertexBuffers,
    uint MaxVertexAttributes,
    ulong MaxVertexBufferArrayStride,
    ulong MaxBufferSize)
{
    internal static ShaderLimits GetShaderLimits(in WGPULimits limits, in WGPUCompatibilityModeLimits stages) => new() {
        MaxStorageBuffersPerShaderStage = Count(limits.MaxStorageBuffersPerShaderStage),
        MaxStorageBuffersInVertexStage = Count(stages.MaxStorageBuffersInVertexStage),
        MaxStorageBuffersInFragmentStage = Count(stages.MaxStorageBuffersInFragmentStage),
        MaxStorageBufferBindingSize = limits.MaxStorageBufferBindingSize,
        MaxUniformBuffersPerShaderStage = Count(limits.MaxUniformBuffersPerShaderStage),
        MaxUniformBufferBindingSize = limits.MaxUniformBufferBindingSize
    };

    // An unspecified stage limit (UINT32_MAX) is constrained by the global per-stage limit.
    private static int Count(uint value) => (int)System.Math.Min(value, int.MaxValue);

    public static GpuTargetProfile Query(WgpuHandle<WGPUDevice> device)
    {
        var limits = Wgpu.GetLimits(device, out var stages);
        return new(GetShaderLimits(in limits, in stages), limits.MaxVertexBuffers, limits.MaxVertexAttributes,
            limits.MaxVertexBufferArrayStride, limits.MaxBufferSize);
    }
}
