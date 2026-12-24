using Sia.RenderGraph;
using Sia.WebGPU;

namespace Sia.Graphics.Reactive;

public sealed partial class WgpuRenderGraphRegistry : RenderGraphDeclarations
{
    private readonly Dictionary<RenderGraphBufferKey, Entry<WgpuHandle<WGPUBuffer>>>
        _bufferBindings = [];
    private readonly Dictionary<RenderGraphTextureKey, Entry<WgpuHandle<WGPUTexture>>>
        _textureBindings = [];
    private readonly Dictionary<RenderGraphPassKey, Entry<WgpuReactiveRenderGraphPassHandler>>
        _passHandlers = [];

    private WgpuRenderGraphPlan? _plan;
    private WgpuRenderGraphBindings? _bindings;
    private WgpuRenderGraphExports? _exports;
    private WgpuRenderGraphPlan? _executedPlan;
    private readonly WgpuRenderGraphViewCache _viewCache = new();
    private readonly WgpuRenderGraphResourcePool _resourcePool = new();
    private readonly WgpuRenderGraphExecutionScratch _executionScratch = new();
    private WgpuHandle<WGPUDevice> _device;
    private WgpuHandle<WGPUQueue> _queue;
    private long _bindingVersion;
    private long _preparedBindingVersion = -1;
    private readonly HashSet<RenderGraphBufferKey> _dirtyBufferBindings = [];
    private readonly HashSet<RenderGraphTextureKey> _dirtyTextureBindings = [];
    private readonly HashSet<RenderGraphPassKey> _dirtyPassHandlers = [];

    public int LastRenderPassCount { get; private set; }

    public bool IsConfigured => !_device.IsNull && !_queue.IsNull;

    public WgpuRenderGraphPlan? CurrentPlan => _plan;

    public WgpuRenderGraphResourcePoolStats ResourcePoolStats => _resourcePool.Stats;

    public void Configure(
        WgpuHandle<WGPUDevice> device,
        WgpuHandle<WGPUQueue> queue)
    {
        ThrowIfDisposed();
        if (device.IsNull) {
            throw new ArgumentException("The WebGPU device is null.", nameof(device));
        }
        if (queue.IsNull) {
            throw new ArgumentException("The WebGPU queue is null.", nameof(queue));
        }
        if (_device != device || _queue != queue) {
            _exports?.Dispose();
            _exports = null;
            _executedPlan = null;
            _viewCache.Clear();
            _resourcePool.Clear();
            LastRenderPassCount = 0;
        }
        _device = device;
        _queue = queue;
    }

    public WgpuRenderGraphPlan PreparePlan()
    {
        ThrowIfDisposed();
        return _plan ??= WgpuRenderGraphLowerer.Lower(PrepareGraph());
    }

    public WgpuRenderGraphBindings PrepareBindings()
    {
        var plan = PreparePlan();
        if (_bindings != null &&
            _preparedBindingVersion == _bindingVersion &&
            ReferenceEquals(_bindings.Plan, plan)) {
            return _bindings;
        }

        _bindings = BuildBindings(plan);
        _preparedBindingVersion = _bindingVersion;
        return _bindings;
    }

    public void Execute()
    {
        ThrowIfDisposed();
        if (!IsConfigured) {
            throw new InvalidOperationException(
                "Configure the reactive render graph with a WebGPU device and queue before execution.");
        }

        var plan = PreparePlan();
        var bindings = PrepareBindings();
        int renderPassCount;
        if (_exportedBuffers.Count == 0 && _exportedTextures.Count == 0) {
            WgpuRenderGraphExecutor.ExecuteWithoutExports(
                plan,
                _device,
                _queue,
                bindings,
                _viewCache,
                _executionScratch,
                _resourcePool,
                out renderPassCount);
            _exports?.Dispose();
            _exports = null;
        }
        else {
            var nextExports = WgpuRenderGraphExecutor.Execute(
                plan,
                _device,
                _queue,
                bindings,
                _viewCache,
                _executionScratch,
                _resourcePool,
                out renderPassCount);
            _exports?.Dispose();
            _exports = nextExports;
        }
        _executedPlan = plan;
        LastRenderPassCount = renderPassCount;
        ExecutionCount++;
    }

    public WgpuHandle<WGPUBuffer> GetExportedBuffer(RenderGraphBufferKey key)
    {
        var plan = PreparePlan();
        if (_exports == null || !ReferenceEquals(_executedPlan, plan)) {
            throw new InvalidOperationException(
                "The current reactive render graph has not been executed.");
        }
        return _exports.GetBuffer(GetBufferHandle(key));
    }

    public WgpuHandle<WGPUTexture> GetExportedTexture(RenderGraphTextureKey key)
    {
        var plan = PreparePlan();
        if (_exports == null || !ReferenceEquals(_executedPlan, plan)) {
            throw new InvalidOperationException(
                "The current reactive render graph has not been executed.");
        }
        return _exports.GetTexture(GetTextureHandle(key));
    }

    protected override void Invalidate()
    {
        _plan = null;
        _bindings = null;
        _preparedBindingVersion = -1;
        _passAdapters.Clear();
        _viewCache.Clear();
    }

    protected override void OnDispose()
    {
        _exports?.Dispose();
        _exports = null;
        _executedPlan = null;
        _viewCache.Dispose();
        _resourcePool.Dispose();
        _executionScratch.Clear();
        _passAdapters.Clear();
        _dirtyBufferBindings.Clear();
        _dirtyTextureBindings.Clear();
        _dirtyPassHandlers.Clear();
        _bindings = null;
        _plan = null;
        _bufferBindings.Clear();
        _textureBindings.Clear();
        _passHandlers.Clear();
        _device = default;
        _queue = default;
    }
}
