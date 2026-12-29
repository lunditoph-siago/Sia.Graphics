using Sia.RenderGraph;
using Sia.WebGPU;

namespace Sia.Graphics.Reactive;

public readonly struct WgpuReactiveRenderGraphPassContext
{
    private readonly IReadOnlyDictionary<RenderGraphBufferKey, RenderGraphBufferHandle>
        _buffers;
    private readonly IReadOnlyDictionary<RenderGraphTextureKey, RenderGraphTextureHandle>
        _textures;
    private readonly WgpuRenderGraphPassContext _context;

    private WgpuReactiveRenderGraphPassContext(
        WgpuRenderGraphPassContext context,
        IReadOnlyDictionary<RenderGraphBufferKey, RenderGraphBufferHandle> buffers,
        IReadOnlyDictionary<RenderGraphTextureKey, RenderGraphTextureHandle> textures)
    {
        _context = context;
        _buffers = buffers;
        _textures = textures;
    }

    public static WgpuRenderGraphPassHandler Bind(
        WgpuReactiveRenderGraphPassHandler handler,
        IReadOnlyDictionary<RenderGraphBufferKey, RenderGraphBufferHandle> buffers,
        IReadOnlyDictionary<RenderGraphTextureKey, RenderGraphTextureHandle> textures)
    {
        ArgumentNullException.ThrowIfNull(handler);
        ArgumentNullException.ThrowIfNull(buffers);
        ArgumentNullException.ThrowIfNull(textures);
        var executing = false;
        return context => {
            if (executing)
                throw new InvalidOperationException("A reactive render graph pass handler cannot be entered recursively.");
            executing = true;
            try {
                handler(new(context, buffers, textures));
            }
            finally {
                executing = false;
            }
        };
    }

    public CompiledRenderGraphPass Pass => _context.Pass;

    public WgpuHandle<WGPUCommandEncoder> CommandEncoder => _context.CommandEncoder;

    public WgpuHandle<WGPUBuffer> GetBuffer(RenderGraphBufferKey key) =>
        _context.GetBuffer(GetBufferHandle(key));

    public WgpuHandle<WGPUTexture> GetTexture(RenderGraphTextureKey key) =>
        _context.GetTexture(GetTextureHandle(key));

    public WgpuHandle<WGPUTextureView> GetTextureView(
        RenderGraphTextureKey key,
        bool cacheable = true) =>
        _context.GetTextureView(GetTextureHandle(key), cacheable);

    public WgpuHandle<WGPUTextureView> GetTextureView(
        RenderGraphTextureKey key,
        RenderGraphTextureSubresourceRange subresources,
        bool cacheable = true) =>
        _context.GetTextureView(GetTextureHandle(key), subresources, cacheable);

    public WgpuHandle<WGPURenderPassEncoder> GetOrBeginRenderPass(
        WgpuReactiveRenderGraphColorAttachment colorAttachment) =>
        GetOrBeginRenderPass(colorAttachment, depthStencilAttachment: null);

    public WgpuHandle<WGPURenderPassEncoder> GetOrBeginRenderPass(
        WgpuReactiveRenderGraphColorAttachment colorAttachment,
        WgpuReactiveRenderGraphDepthStencilAttachment? depthStencilAttachment) =>
        _context.GetOrBeginRenderPass(
            new WgpuRenderGraphColorAttachment(
                GetTextureHandle(colorAttachment.Texture),
                colorAttachment.LoadOp,
                colorAttachment.StoreOp,
                colorAttachment.ClearValue,
                colorAttachment.Subresources,
                colorAttachment.Cacheable),
            Lower(depthStencilAttachment));

    public WgpuHandle<WGPURenderPassEncoder> GetOrBeginRenderPass(
        WgpuReactiveRenderGraphDepthStencilAttachment depthStencilAttachment) =>
        _context.GetOrBeginRenderPass(Lower(depthStencilAttachment)!.Value);

    public WgpuHandle<WGPURenderPassEncoder> GetOrBeginRenderPass(
        ReadOnlySpan<WgpuReactiveRenderGraphColorAttachment> colorAttachments) =>
        GetOrBeginRenderPass(colorAttachments, depthStencilAttachment: null);

    public WgpuHandle<WGPURenderPassEncoder> GetOrBeginRenderPass(
        ReadOnlySpan<WgpuReactiveRenderGraphColorAttachment> colorAttachments,
        WgpuReactiveRenderGraphDepthStencilAttachment? depthStencilAttachment)
    {
        var lowered =
            colorAttachments.Length <= 8
                ? stackalloc WgpuRenderGraphColorAttachment[colorAttachments.Length]
                : new WgpuRenderGraphColorAttachment[colorAttachments.Length];
        for (var index = 0; index < colorAttachments.Length; index++) {
            var attachment = colorAttachments[index];
            lowered[index] = new WgpuRenderGraphColorAttachment(
                GetTextureHandle(attachment.Texture),
                attachment.LoadOp,
                attachment.StoreOp,
                attachment.ClearValue,
                attachment.Subresources,
                attachment.Cacheable);
        }

        return _context.GetOrBeginRenderPass(lowered, Lower(depthStencilAttachment));
    }

    private WgpuRenderGraphDepthStencilAttachment? Lower(
        WgpuReactiveRenderGraphDepthStencilAttachment? depthStencilAttachment) =>
        depthStencilAttachment is { } depthStencil
            ? new WgpuRenderGraphDepthStencilAttachment(
                GetTextureHandle(depthStencil.Texture),
                depthStencil.DepthLoadOp,
                depthStencil.DepthStoreOp,
                depthStencil.DepthClearValue,
                depthStencil.DepthReadOnly,
                depthStencil.StencilLoadOp,
                depthStencil.StencilStoreOp,
                depthStencil.StencilClearValue,
                depthStencil.StencilReadOnly,
                depthStencil.Subresources,
                depthStencil.Cacheable)
            : null;

    public WgpuHandle<WGPUComputePassEncoder> GetOrBeginComputePass() =>
        _context.GetOrBeginComputePass();

    private RenderGraphBufferHandle GetBufferHandle(RenderGraphBufferKey key)
    {
        _ = _context.Execution;
        return _buffers.TryGetValue(key, out var handle)
            ? handle
            : throw new KeyNotFoundException($"Render graph buffer '{key}' is not registered.");
    }

    private RenderGraphTextureHandle GetTextureHandle(RenderGraphTextureKey key)
    {
        _ = _context.Execution;
        return _textures.TryGetValue(key, out var handle)
            ? handle
            : throw new KeyNotFoundException($"Render graph texture '{key}' is not registered.");
    }
}
