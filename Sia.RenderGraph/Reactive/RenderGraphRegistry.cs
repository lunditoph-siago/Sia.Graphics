using Sia.RenderGraph;

namespace Sia.Graphics.Reactive;

/// <summary>Owns graph-local resources. The device and imported resources are borrowed.</summary>
public sealed partial class RenderGraphRegistry : RenderGraphDeclarations
{
    private readonly Dictionary<RenderGraphBufferKey, Entry<IBufferOwner>> _buffersIn = [];
    private readonly Dictionary<RenderGraphTextureKey, Entry<ITextureOwner>> _texturesIn = [];
    private readonly Dictionary<RenderGraphPassKey, Entry<Func<RenderGraphRegistry, RenderGraphPassHandler>>> _handlers = [];
    private readonly Dictionary<RenderGraphBufferKey, IBufferOwner> _ownedBuffers = [];
    private readonly Dictionary<RenderGraphTextureKey, ITextureOwner> _ownedTextures = [];
    private readonly Dictionary<RenderGraphBufferHandle, IBufferOwner> _boundBuffers = [];
    private readonly Dictionary<RenderGraphTextureHandle, (TextureId Id, TextureDesc Desc)> _boundTextures = [];
    private RenderGraphTextureHandle _frameHandle;
    private PassBindings[]? _orderedHandlers;
    private IGraphicsDevice? _device;
    private bool _executing;

    public IGraphicsDevice Device => _device ?? throw new InvalidOperationException("Configure the render graph first.");
    public Ticket? LastSubmission { get; private set; }

    public void Configure(IGraphicsDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);
        CheckMutable();
        if (ReferenceEquals(_device, device)) return;
        ReleaseResources();
        _device = device;
    }

    public RenderGraphRegistration BindImportedBuffer(RenderGraphBufferKey key, IBufferOwner buffer)
    {
        Validate(key);
        return Bind(_buffersIn, key, buffer);
    }

    public RenderGraphRegistration BindImportedTexture(RenderGraphTextureKey key, ITextureOwner texture)
    {
        Validate(key);
        return Bind(_texturesIn, key, texture);
    }

    public RenderGraphRegistration BindPassHandler(RenderGraphPassKey key, RenderGraphPassHandler handler)
    {
        Validate(key);
        ArgumentNullException.ThrowIfNull(handler);
        return Bind(_handlers, key, _ => handler);
    }

    public Ticket Execute(ReadOnlySpan<Ticket> waits = default)
        => ExecuteCore(null, default, waits);

    public Ticket Execute(RenderGraphTextureKey key, scoped in SurfaceFrame frame, ReadOnlySpan<Ticket> waits = default)
        => ExecuteCore(key, in frame, waits);

    private Ticket ExecuteCore(RenderGraphTextureKey? key, scoped in SurfaceFrame frame, ReadOnlySpan<Ticket> waits)
    {
        CheckMutable();
        var device = Device;
        var graph = PrepareGraph();
        RenderGraphTextureHandle handle = default;
        if (key is { } surface) {
            if (!_importedTextures.ContainsKey(surface) || _texturesIn.ContainsKey(surface)
                || _exportedTextures.ContainsKey(surface))
                throw new InvalidOperationException($"Expected an unbound, non-exported surface import '{surface}'.");
            handle = _textureHandles[surface];
            var resource = graph.GetTexture(handle);
            var desc = Describe(resource);
            if (!resource.Lifetime.IsUsed || !desc.Usage.HasFlag(TextureUsage.Attachment)
                || frame.Color.Id.Device != device.Id || frame.Desc with { Usage = desc.Usage } != desc
                || (frame.Desc.Usage & desc.Usage) != desc.Usage)
                throw new InvalidOperationException($"The frame does not match surface import '{surface}'.");
        }
        if (_orderedHandlers != null && handle != _frameHandle)
            throw new InvalidOperationException("The graph requires the same surface import on each execution.");
        _executing = true;
        try {
            _frameHandle = handle;
            if (handle.IsValid) _boundTextures[handle] = (frame.Color.Id, frame.Desc);
            var handlers = _orderedHandlers ??= PrepareBindings(graph);
            using var batch = device.Queue.Begin();
            LastSubmission = null;
            foreach (var pass in handlers) {
                var context = new RenderGraphPassContext(this, pass, batch);
                pass.Handler(context);
            }
            var ticket = batch.Submit(waits);
            LastSubmission = ticket;
            ExecutionCount++;
            return ticket;
        }
        finally {
            if (handle.IsValid) _boundTextures.Remove(handle);
            _executing = false;
        }
    }

    public Slice<BufferId, T> GetExportedBuffer<T>(RenderGraphBufferKey key)
        where T : unmanaged
    {
        if (LastSubmission == null || !_exportedBuffers.ContainsKey(key))
            throw new InvalidOperationException($"Buffer '{key}' has no current export.");
        return Buffer(key).Slice<T>();
    }

    public TextureId GetExportedTexture(RenderGraphTextureKey key)
    {
        if (LastSubmission == null || !_exportedTextures.ContainsKey(key))
            throw new InvalidOperationException($"Texture '{key}' has no current export.");
        return Texture(key).Id;
    }

    internal IBufferOwner Buffer(RenderGraphBufferHandle handle) => _boundBuffers[handle];
    internal (TextureId Id, TextureDesc Desc) Texture(RenderGraphTextureHandle handle) => _boundTextures[handle];

    internal IBufferOwner Buffer(RenderGraphBufferKey key)
        => _buffersIn.TryGetValue(key, out var owner) ? owner.Value : _ownedBuffers[key];

    internal (TextureId Id, TextureDesc Desc) Texture(RenderGraphTextureKey key)
        => _boundTextures[_textureHandles[key]];

    protected override void CheckMutable()
    {
        base.CheckMutable();
        if (_executing) throw new InvalidOperationException("Cannot change or re-enter an executing graph.");
    }

    protected override void BindingsChanged()
    {
        _boundBuffers.Clear();
        _boundTextures.Clear();
        _frameHandle = default;
        _orderedHandlers = null;
        LastSubmission = null;
    }

    protected override void Invalidate()
    {
        BindingsChanged();
        foreach (var buffer in _ownedBuffers.Values) buffer.Dispose();
        foreach (var texture in _ownedTextures.Values) texture.Dispose();
        _ownedBuffers.Clear();
        _ownedTextures.Clear();
    }

    private protected override void ReleaseResources()
    {
        Invalidate();
        _passPipelines.Clear();
        foreach (var pipeline in _pipelines.Values) pipeline.Owner.Dispose();
        _pipelines.Clear();
    }

    protected override void OnDispose()
    {
        ReleaseResources();
        _buffersIn.Clear();
        _texturesIn.Clear();
        _handlers.Clear();
        _device = null;
    }
}
