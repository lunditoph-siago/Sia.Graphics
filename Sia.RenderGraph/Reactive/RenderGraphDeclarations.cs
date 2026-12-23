using Sia.RenderGraph;

namespace Sia.Graphics.Reactive;

public abstract partial class RenderGraphDeclarations : IAddon, IDisposable
{
    protected sealed record Entry<T>(long Id, T Value);

    private sealed record PassEntry(
        long Id,
        long Order,
        string Name,
        RenderGraphPassDeclaration Declaration,
        RenderGraphPassKind Kind);

    protected readonly Dictionary<RenderGraphBufferKey, Entry<RenderGraphBufferDescriptor>>
        _buffers = [];
    protected readonly Dictionary<RenderGraphBufferKey, Entry<RenderGraphBufferDescriptor>>
        _importedBuffers = [];
    protected readonly Dictionary<RenderGraphTextureKey, Entry<RenderGraphTextureDescriptor>>
        _textures = [];
    protected readonly Dictionary<RenderGraphTextureKey, Entry<RenderGraphTextureDescriptor>>
        _importedTextures = [];
    protected readonly Dictionary<RenderGraphBufferKey, Entry<RenderGraphBufferUsage>>
        _exportedBuffers = [];
    protected readonly Dictionary<RenderGraphTextureKey, Entry<RenderGraphTextureUsage>>
        _exportedTextures = [];
    private readonly Dictionary<RenderGraphPassKey, PassEntry> _passes = [];

    protected Dictionary<RenderGraphBufferKey, RenderGraphBufferHandle> _bufferHandles = [];
    protected Dictionary<RenderGraphTextureKey, RenderGraphTextureHandle> _textureHandles = [];
    protected Dictionary<RenderGraphPassKey, RenderGraphPassHandle> _passHandles = [];
    private CompiledRenderGraph? _graph;
    private long _nextRegistrationId;
    private bool _disposed;
    private bool _compiling;

    public long StructureVersion { get; private set; }
    public int CompilationCount { get; private set; }
    public ulong ExecutionCount { get; protected set; }

    public CompiledRenderGraph PrepareGraph()
    {
        ThrowIfDisposed();
        if (_graph != null) return _graph;
        if (_compiling) throw new InvalidOperationException("Recursive graph compilation.");
        _compiling = true;
        try {
            _graph = BuildGraph();
            CompilationCount++;
            return _graph;
        }
        catch {
            ReleaseResources();
            throw;
        }
        finally {
            _compiling = false;
        }
    }

    public RenderGraphBufferHandle GetBufferHandle(RenderGraphBufferKey key)
    {
        PrepareGraph();
        return _bufferHandles.TryGetValue(key, out var handle)
            ? handle
            : throw new KeyNotFoundException(
                $"Render graph buffer '{key}' is not registered.");
    }

    public RenderGraphTextureHandle GetTextureHandle(RenderGraphTextureKey key)
    {
        PrepareGraph();
        return _textureHandles.TryGetValue(key, out var handle)
            ? handle
            : throw new KeyNotFoundException(
                $"Render graph texture '{key}' is not registered.");
    }

    public RenderGraphPassHandle GetPassHandle(RenderGraphPassKey key)
    {
        PrepareGraph();
        return _passHandles.TryGetValue(key, out var handle)
            ? handle
            : throw new KeyNotFoundException(
                $"Render graph pass '{key}' is not registered.");
    }

    public void Dispose()
    {
        if (_disposed) return;
        CheckMutable();
        OnDispose();
        _disposed = true;
        _graph = null;
        _buffers.Clear();
        _importedBuffers.Clear();
        _textures.Clear();
        _importedTextures.Clear();
        _exportedBuffers.Clear();
        _exportedTextures.Clear();
        _passes.Clear();
        _bufferHandles.Clear();
        _textureHandles.Clear();
        _passHandles.Clear();
    }

    void IAddon.OnUninitialize(World world) => Dispose();

    protected abstract void OnDispose();
    protected abstract void Invalidate();
    private protected virtual void ReleaseResources() => Invalidate();

    protected virtual void CheckMutable()
    {
        ThrowIfDisposed();
        if (_compiling) throw new InvalidOperationException("Cannot change a graph during compilation.");
    }
    protected long NextRegistrationId() => ++_nextRegistrationId;
    protected void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);
}
