using Sia.RenderGraph;

namespace Sia.WebGPU;

public readonly record struct WgpuRenderGraphTexturePlan(
    CompiledRenderGraphTexture Resource,
    WGPUTextureDimension Dimension,
    WGPUTextureFormat Format,
    WGPUTextureUsage Usage)
{
    public WgpuHandle<WGPUTexture> Create(WgpuHandle<WGPUDevice> device)
    {
        ValidateUsage(creating: true);
        var resource = Resource.Descriptor;
        using var label = WgpuOwnedString.Create(resource.Name);
        var descriptor = WGPUTextureDescriptor.Default;
        descriptor.Label = label.View;
        descriptor.Usage = Usage;
        descriptor.Dimension = Dimension;
        descriptor.Size = new WGPUExtent3D {
            Width = resource.Width,
            Height = resource.Height,
            DepthOrArrayLayers = resource.DepthOrArrayLayers,
        };
        descriptor.Format = Format;
        descriptor.MipLevelCount = resource.MipLevelCount;
        descriptor.SampleCount = resource.SampleCount;
        var texture = Wgpu.CreateTexture(device, in descriptor);
        if (texture.IsNull) {
            throw new InvalidOperationException(
                $"WebGPU could not create texture '{resource.Name}'.");
        }
        return texture;
    }

    public WGPUTextureUsage ValidateImported(WgpuHandle<WGPUTexture> handle)
    {
        ValidateUsage();
        var actual = Wgpu.GetTextureInfo(handle);
        var descriptor = Resource.Descriptor;
        if (actual.Size.Width != descriptor.Width ||
            actual.Size.Height != descriptor.Height ||
            actual.Size.DepthOrArrayLayers != descriptor.DepthOrArrayLayers ||
            actual.Dimension != Dimension ||
            actual.Format != Format ||
            actual.MipLevelCount != descriptor.MipLevelCount ||
            actual.SampleCount != descriptor.SampleCount ||
            (actual.Usage & Usage) != Usage) {
            throw new InvalidOperationException(
                $"Imported texture '{descriptor.Name}' does not match the compiled render graph descriptor.");
        }
        return actual.Usage;
    }

    public void ValidateUsage(bool creating = false)
    {
        if (Usage == WGPUTextureUsage.None && (creating || Resource.Lifetime.IsUsed && !Resource.IsImported)) {
            throw new NotSupportedException(
                $"Texture '{Resource.Descriptor.Name}' has no WebGPU usage.");
        }
        if ((Usage & WGPUTextureUsage.TransientAttachment) != 0 &&
            (Usage != (WGPUTextureUsage.TransientAttachment | WGPUTextureUsage.RenderAttachment) ||
                Resource.IsImported || Resource.IsExported)) {
            throw new NotSupportedException(
                $"Texture '{Resource.Descriptor.Name}' uses TransientAttachment outside its WebGPU constraints.");
        }
    }
}
