namespace Sia.RenderGraph;

public readonly record struct RenderGraphTextureSubresourceRange(
    uint BaseMipLevel,
    uint MipLevelCount,
    uint BaseArrayLayer,
    uint ArrayLayerCount,
    RenderGraphTextureAspect Aspect = RenderGraphTextureAspect.All)
{
    public static RenderGraphTextureSubresourceRange Whole => default;

    public RenderGraphTextureSubresourceRange Normalize(in RenderGraphTextureDescriptor descriptor)
        => RenderGraphValidation.Normalize(descriptor, this);

    public bool Contains(in RenderGraphTextureSubresourceRange view)
        => Contains(BaseMipLevel, MipLevelCount, view.BaseMipLevel, view.MipLevelCount)
            && Contains(BaseArrayLayer, ArrayLayerCount, view.BaseArrayLayer, view.ArrayLayerCount)
            && (Aspect == RenderGraphTextureAspect.All || Aspect == view.Aspect);

    private static bool Contains(uint start, uint count, uint viewStart, uint viewCount)
        => viewStart >= start && (count == 0 ||
            viewCount != 0 && (ulong)viewStart + viewCount <= (ulong)start + count);
}
