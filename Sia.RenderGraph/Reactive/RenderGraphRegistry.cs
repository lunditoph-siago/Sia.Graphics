using Sia.RenderGraph;

namespace Sia.Graphics.Reactive;

/// <summary>Owns graph-local resources. The device and imported resources are borrowed.</summary>
public sealed partial class RenderGraphRegistry : RenderGraphDeclarations
{
    private readonly Dictionary<RenderGraphBufferKey, Entry<IBufferOwner>> _buffersIn = [];
    private readonly Dictionary<RenderGraphTextureKey, Entry<ITextureOwner>> _texturesIn = [];
    private readonly Dictionary<RenderGraphPassKey, Entry<Func<RenderGraphRegistry, RenderGraphPassHandler>>> _handlers = [];
    private readonly Dictionary<object, IDisposable> _pipelines = [];
    private readonly Dictionary<RenderGraphBufferKey, IBufferOwner> _ownedBuffers = [];
    private readonly Dictionary<RenderGraphTextureKey, ITextureOwner> _ownedTextures = [];
    private readonly Dictionary<RenderGraphBufferHandle, IBufferOwner> _boundBuffers = [];
    private readonly Dictionary<RenderGraphTextureHandle, ITextureOwner> _boundTextures = [];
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
        Invalidate();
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
    {
        CheckMutable();
        var device = Device;
        var graph = PrepareGraph();
        _executing = true;
        try {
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
    internal ITextureOwner Texture(RenderGraphTextureHandle handle) => _boundTextures[handle];

    internal IBufferOwner Buffer(RenderGraphBufferKey key)
        => _buffersIn.TryGetValue(key, out var owner) ? owner.Value : _ownedBuffers[key];

    internal ITextureOwner Texture(RenderGraphTextureKey key)
        => _texturesIn.TryGetValue(key, out var owner) ? owner.Value : _ownedTextures[key];

    protected override void CheckMutable()
    {
        base.CheckMutable();
        if (_executing) throw new InvalidOperationException("Cannot change or re-enter an executing graph.");
    }

    protected override void BindingsChanged()
    {
        _boundBuffers.Clear();
        _boundTextures.Clear();
        _orderedHandlers = null;
        LastSubmission = null;
    }

    protected override void Invalidate()
    {
        BindingsChanged();
        foreach (var owner in _pipelines.Values) owner.Dispose();
        _pipelines.Clear();
        foreach (var buffer in _ownedBuffers.Values) buffer.Dispose();
        foreach (var texture in _ownedTextures.Values) texture.Dispose();
        _ownedBuffers.Clear();
        _ownedTextures.Clear();
    }

    protected override void OnDispose()
    {
        Invalidate();
        _buffersIn.Clear();
        _texturesIn.Clear();
        _handlers.Clear();
        _device = null;
    }
}
