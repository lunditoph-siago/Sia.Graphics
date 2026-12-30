namespace Sia.WebGPU;

public static unsafe partial class Wgpu
{
    public static WgpuHandle<WGPUCommandEncoder> CreateCommandEncoder(
        WgpuHandle<WGPUDevice> device,
        in WGPUCommandEncoderDescriptor descriptor)
    {
        fixed (WGPUCommandEncoderDescriptor* descriptorPtr = &descriptor) {
            return WgpuHandle<WGPUCommandEncoder>.FromPointer(
                WgpuUnsafe.wgpuDeviceCreateCommandEncoder(GetPointer(device), descriptorPtr));
        }
    }

    public static WgpuHandle<WGPUCommandEncoder> CreateCommandEncoder(WgpuHandle<WGPUDevice> device)
        => CreateCommandEncoder(device, WGPUCommandEncoderDescriptor.Default);

    public static WgpuHandle<WGPUCommandBuffer> FinishCommandEncoder(
        WgpuHandle<WGPUCommandEncoder> commandEncoder)
        => FinishCommandEncoder(commandEncoder, WGPUCommandBufferDescriptor.Default);

    public static WgpuHandle<WGPUCommandBuffer> FinishCommandEncoder(
        WgpuHandle<WGPUCommandEncoder> commandEncoder,
        in WGPUCommandBufferDescriptor descriptor)
    {
        fixed (WGPUCommandBufferDescriptor* descriptorPtr = &descriptor) {
            return WgpuHandle<WGPUCommandBuffer>.FromPointer(
                WgpuUnsafe.wgpuCommandEncoderFinish(GetPointer(commandEncoder), descriptorPtr));
        }
    }
}
