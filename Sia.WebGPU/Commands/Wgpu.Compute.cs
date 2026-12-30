using Sia.Graphics;

namespace Sia.WebGPU;

public static unsafe partial class Wgpu
{
    public static WgpuHandle<WGPUComputePassEncoder> BeginComputePass(
        WgpuHandle<WGPUCommandEncoder> commandEncoder,
        in WGPUComputePassDescriptor descriptor)
    {
        fixed (WGPUComputePassDescriptor* descriptorPtr = &descriptor) {
            return WgpuHandle<WGPUComputePassEncoder>.FromPointer(
                WgpuUnsafe.wgpuCommandEncoderBeginComputePass(GetPointer(commandEncoder), descriptorPtr));
        }
    }

    public static WgpuHandle<WGPUComputePassEncoder> BeginComputePass(
        WgpuHandle<WGPUCommandEncoder> commandEncoder) =>
        BeginComputePass(commandEncoder, WGPUComputePassDescriptor.Default);

    public static void SetComputePipeline(
        WgpuHandle<WGPUComputePassEncoder> computePass,
        WgpuHandle<WGPUComputePipeline> pipeline) =>
        WgpuUnsafe.wgpuComputePassEncoderSetPipeline(GetPointer(computePass), GetPointer(pipeline));

    public static void SetBindGroup(
        WgpuHandle<WGPUComputePassEncoder> computePass,
        uint groupIndex,
        WgpuHandle<WGPUBindGroup> bindGroup,
        ReadOnlySpan<uint> dynamicOffsets = default)
    {
        fixed (uint* dynamicOffsetsPtr = dynamicOffsets) {
            WgpuUnsafe.wgpuComputePassEncoderSetBindGroup(
                GetPointer(computePass),
                groupIndex,
                bindGroup.Pointer,
                (nuint)dynamicOffsets.Length,
                dynamicOffsetsPtr);
        }
    }

    public static void DispatchWorkgroups(
        WgpuHandle<WGPUComputePassEncoder> computePass,
        Grid groups)
        => DispatchWorkgroups(computePass, groups.X, groups.Y, groups.Z);

    public static void DispatchWorkgroups(
        WgpuHandle<WGPUComputePassEncoder> computePass,
        uint workgroupCountX,
        uint workgroupCountY = 1,
        uint workgroupCountZ = 1) =>
        WgpuUnsafe.wgpuComputePassEncoderDispatchWorkgroups(
            GetPointer(computePass), workgroupCountX, workgroupCountY, workgroupCountZ);

    public static void DispatchWorkgroupsIndirect(
        WgpuHandle<WGPUComputePassEncoder> computePass,
        WgpuHandle<WGPUBuffer> indirectBuffer,
        ulong indirectOffset = 0) =>
        WgpuUnsafe.wgpuComputePassEncoderDispatchWorkgroupsIndirect(
            GetPointer(computePass), GetPointer(indirectBuffer), indirectOffset);

    public static void EndComputePass(WgpuHandle<WGPUComputePassEncoder> computePass) =>
        WgpuUnsafe.wgpuComputePassEncoderEnd(GetPointer(computePass));
}
