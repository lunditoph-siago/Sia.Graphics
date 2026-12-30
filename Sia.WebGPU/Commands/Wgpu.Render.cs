using System.Runtime.CompilerServices;

namespace Sia.WebGPU;

public static unsafe partial class Wgpu
{
    public static WgpuHandle<WGPURenderPassEncoder> BeginRenderPass(
        WgpuHandle<WGPUCommandEncoder> commandEncoder,
        in WGPURenderPassDescriptor descriptor)
    {
        fixed (WGPURenderPassDescriptor* descriptorPtr = &descriptor) {
            return WgpuHandle<WGPURenderPassEncoder>.FromPointer(
                WgpuUnsafe.wgpuCommandEncoderBeginRenderPass(GetPointer(commandEncoder), descriptorPtr));
        }
    }

    public static void SetRenderPipeline(
        WgpuHandle<WGPURenderPassEncoder> renderPass,
        WgpuHandle<WGPURenderPipeline> pipeline) =>
        WgpuUnsafe.wgpuRenderPassEncoderSetPipeline(GetPointer(renderPass), GetPointer(pipeline));

    public static void SetBindGroup(
        WgpuHandle<WGPURenderPassEncoder> renderPass,
        uint groupIndex,
        WgpuHandle<WGPUBindGroup> bindGroup,
        ReadOnlySpan<uint> dynamicOffsets = default)
    {
        fixed (uint* dynamicOffsetsPtr = dynamicOffsets) {
            WgpuUnsafe.wgpuRenderPassEncoderSetBindGroup(
                GetPointer(renderPass),
                groupIndex,
                bindGroup.Pointer,
                (nuint)dynamicOffsets.Length,
                dynamicOffsetsPtr);
        }
    }

    public static void SetIndexBuffer(
        WgpuHandle<WGPURenderPassEncoder> renderPass,
        WgpuHandle<WGPUBuffer> buffer,
        WGPUIndexFormat format,
        ulong offset = 0,
        ulong? size = null)
    {
        var bindingSize = GetBindingSize(GetBufferSize(buffer), offset, size);
        WgpuUnsafe.wgpuRenderPassEncoderSetIndexBuffer(
            GetPointer(renderPass),
            GetPointer(buffer),
            GetIndexFormat(format),
            offset,
            bindingSize);
    }

    public static void SetIndexBuffer(
        WgpuHandle<WGPURenderPassEncoder> renderPass,
        WgpuHandle<WGPUBuffer> buffer,
        WGPUIndexFormat format,
        in WgpuBufferInfo info,
        ulong offset = 0,
        ulong? size = null) =>
        WgpuUnsafe.wgpuRenderPassEncoderSetIndexBuffer(
            GetPointer(renderPass), GetPointer(buffer), GetIndexFormat(format),
            offset, GetBindingSize(info.Size, offset, size));

    public static void SetVertexBuffer(
        WgpuHandle<WGPURenderPassEncoder> renderPass,
        uint slot,
        WgpuHandle<WGPUBuffer> buffer,
        ulong offset = 0,
        ulong? size = null)
    {
        if (buffer.IsNull) {
            WgpuUnsafe.wgpuRenderPassEncoderSetVertexBuffer(
                GetPointer(renderPass), slot, null, offset, size ?? ulong.MaxValue);
            return;
        }
        var bindingSize = GetBindingSize(GetBufferSize(buffer), offset, size);
        WgpuUnsafe.wgpuRenderPassEncoderSetVertexBuffer(
            GetPointer(renderPass),
            slot,
            GetPointer(buffer),
            offset,
            bindingSize);
    }

    public static void SetVertexBuffer(
        WgpuHandle<WGPURenderPassEncoder> renderPass,
        uint slot,
        WgpuHandle<WGPUBuffer> buffer,
        in WgpuBufferInfo info,
        ulong offset = 0,
        ulong? size = null) =>
        WgpuUnsafe.wgpuRenderPassEncoderSetVertexBuffer(
            GetPointer(renderPass), slot, GetPointer(buffer),
            offset, GetBindingSize(info.Size, offset, size));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong GetBindingSize(ulong bufferSize, ulong offset, ulong? size)
    {
        if (offset > bufferSize) throw new ArgumentOutOfRangeException(nameof(offset));
        var bindingSize = size ?? bufferSize - offset;
        if (bindingSize > bufferSize - offset) throw new ArgumentOutOfRangeException(nameof(size));
        return bindingSize;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static WGPUIndexFormat GetIndexFormat(WGPUIndexFormat format) =>
        format is WGPUIndexFormat.Uint16 or WGPUIndexFormat.Uint32
            ? format
            : throw new ArgumentOutOfRangeException(nameof(format));

    public static void Draw(
        WgpuHandle<WGPURenderPassEncoder> renderPass,
        uint vertexCount,
        uint instanceCount = 1,
        uint firstVertex = 0,
        uint firstInstance = 0) =>
        WgpuUnsafe.wgpuRenderPassEncoderDraw(GetPointer(renderPass), vertexCount, instanceCount, firstVertex, firstInstance);

    public static void DrawIndexed(
        WgpuHandle<WGPURenderPassEncoder> renderPass,
        uint indexCount,
        uint instanceCount = 1,
        uint firstIndex = 0,
        int baseVertex = 0,
        uint firstInstance = 0) =>
        WgpuUnsafe.wgpuRenderPassEncoderDrawIndexed(
            GetPointer(renderPass), indexCount, instanceCount, firstIndex, baseVertex, firstInstance);

    public static void DrawIndirect(
        WgpuHandle<WGPURenderPassEncoder> renderPass,
        WgpuHandle<WGPUBuffer> indirectBuffer,
        ulong indirectOffset = 0) =>
        WgpuUnsafe.wgpuRenderPassEncoderDrawIndirect(
            GetPointer(renderPass), GetPointer(indirectBuffer), indirectOffset);

    public static void DrawIndexedIndirect(
        WgpuHandle<WGPURenderPassEncoder> renderPass,
        WgpuHandle<WGPUBuffer> indirectBuffer,
        ulong indirectOffset = 0) =>
        WgpuUnsafe.wgpuRenderPassEncoderDrawIndexedIndirect(
            GetPointer(renderPass), GetPointer(indirectBuffer), indirectOffset);

    public static void EndRenderPass(WgpuHandle<WGPURenderPassEncoder> renderPass) =>
        WgpuUnsafe.wgpuRenderPassEncoderEnd(GetPointer(renderPass));
}
