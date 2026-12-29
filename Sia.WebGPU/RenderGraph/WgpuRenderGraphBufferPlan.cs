using Sia.RenderGraph;

namespace Sia.WebGPU;

public readonly record struct WgpuRenderGraphBufferPlan(
    CompiledRenderGraphBuffer Resource,
    WGPUBufferUsage Usage)
{
    public WgpuHandle<WGPUBuffer> Create(WgpuHandle<WGPUDevice> device)
    {
        ValidateUsage(creating: true);
        return Create(device, Resource.Descriptor, Usage);
    }

    public WGPUBufferUsage ValidateImported(WgpuHandle<WGPUBuffer> handle)
    {
        ValidateUsage();
        var actual = Wgpu.GetBufferInfo(handle);
        if (actual.Size < Resource.Descriptor.Size || (actual.Usage & Usage) != Usage) {
            throw new InvalidOperationException(
                $"Imported buffer '{Resource.Descriptor.Name}' does not match the compiled render graph descriptor.");
        }
        return actual.Usage;
    }

    public void ValidateUsage(bool creating = false)
    {
        if (Usage == WGPUBufferUsage.None && (creating || Resource.Lifetime.IsUsed && !Resource.IsImported)) {
            throw new NotSupportedException(
                $"Buffer '{Resource.Descriptor.Name}' has no WebGPU usage.");
        }
        if ((Usage & WGPUBufferUsage.MapRead) != 0 &&
            (Usage & ~(WGPUBufferUsage.MapRead | WGPUBufferUsage.CopyDst)) != 0) {
            throw new NotSupportedException(
                $"Buffer '{Resource.Descriptor.Name}' combines MapRead with unsupported WebGPU usage flags.");
        }
        if ((Usage & WGPUBufferUsage.MapWrite) != 0 &&
            (Usage & ~(WGPUBufferUsage.MapWrite | WGPUBufferUsage.CopySrc)) != 0) {
            throw new NotSupportedException(
                $"Buffer '{Resource.Descriptor.Name}' combines MapWrite with unsupported WebGPU usage flags.");
        }
    }

    internal static WgpuHandle<WGPUBuffer> Create(
        WgpuHandle<WGPUDevice> device,
        in RenderGraphBufferDescriptor resource,
        WGPUBufferUsage usage)
    {
        using var label = WgpuOwnedString.Create(resource.Name);
        var descriptor = WGPUBufferDescriptor.Default;
        descriptor.Label = label.View;
        descriptor.Size = resource.Size;
        descriptor.Usage = usage;
        var buffer = Wgpu.CreateBuffer(device, in descriptor);
        if (buffer.IsNull) {
            throw new InvalidOperationException(
                $"WebGPU could not create buffer '{resource.Name}'.");
        }
        return buffer;
    }
}
