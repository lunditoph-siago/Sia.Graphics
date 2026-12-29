using Sia.RenderGraph;

namespace Sia.WebGPU;

public sealed class WgpuRenderGraphExecutionScratch
{
    internal readonly Dictionary<RenderGraphBufferHandle, WgpuHandle<WGPUBuffer>> _buffers = [];
    internal readonly Dictionary<RenderGraphTextureHandle, WgpuHandle<WGPUTexture>> _textures = [];
    internal readonly HashSet<RenderGraphBufferHandle> _ownedBuffers = [];
    internal readonly HashSet<RenderGraphTextureHandle> _ownedTextures = [];
    internal readonly List<WgpuHandle<WGPUTextureView>> _transientViews = [];

    internal WgpuRenderGraphGroupRenderPassState GroupRenderPass { get; } = new();
    internal ulong PassVersion { get; private set; }
    internal WgpuRenderGraphPlan? Plan { get; private set; }
    internal CompiledRenderGraphPass? Pass { get; private set; }
    internal WgpuHandle<WGPUCommandEncoder> CommandEncoder { get; private set; }
    internal WgpuRenderGraphViewCache? ViewCache { get; private set; }
    private bool _executing;

    public void Clear()
    {
        if (_executing) {
            throw new InvalidOperationException("Render graph execution scratch is already in use.");
        }
        _buffers.Clear();
        _textures.Clear();
        _ownedBuffers.Clear();
        _ownedTextures.Clear();
        _transientViews.Clear();
    }

    internal WgpuHandle<WGPUDevice> Device { get; private set; }
    internal WgpuRenderGraphResourcePool? ResourcePool { get; private set; }
    internal WgpuHandle<WGPUBuffer> _loopStatus;
    internal bool _firstIteration;

    internal void BeginExecution(WgpuHandle<WGPUDevice> device, WgpuRenderGraphResourcePool? resourcePool)
    {
        Clear();
        Device = device;
        ResourcePool = resourcePool;
        _executing = true;
    }

    internal void EndExecution()
    {
        Device = default;
        ResourcePool = null;
        _loopStatus = default;
        _firstIteration = false;
        _executing = false;
    }

    internal void InvokePass(
        WgpuRenderGraphPlan plan,
        CompiledRenderGraphPass pass,
        WgpuHandle<WGPUCommandEncoder> commandEncoder,
        WgpuRenderGraphViewCache viewCache,
        WgpuRenderGraphPassHandler handler)
    {
        Plan = plan;
        Pass = pass;
        CommandEncoder = commandEncoder;
        ViewCache = viewCache;
        try {
            handler(new WgpuRenderGraphPassContext(this));
        }
        finally {
            ++PassVersion;
            Plan = null;
            Pass = null;
            CommandEncoder = default;
            ViewCache = null;
        }
    }
}
