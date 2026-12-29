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
        => view.BaseMipLevel >= BaseMipLevel && view.BaseArrayLayer >= BaseArrayLayer
            && (ulong)view.BaseMipLevel + view.MipLevelCount <= (ulong)BaseMipLevel + MipLevelCount
            && (ulong)view.BaseArrayLayer + view.ArrayLayerCount <= (ulong)BaseArrayLayer + ArrayLayerCount
            && (Aspect == RenderGraphTextureAspect.All || Aspect == view.Aspect);
}
