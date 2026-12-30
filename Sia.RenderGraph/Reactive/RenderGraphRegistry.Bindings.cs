using Sia.RenderGraph;

namespace Sia.Graphics.Reactive;

public sealed partial class RenderGraphRegistry
{
    private Func<RenderGraphRegistry, RenderGraphPassHandler>[] CollectHandlers(CompiledRenderGraph graph)
    {
        var prepare = new Func<RenderGraphRegistry, RenderGraphPassHandler>[graph.Passes.Count];
        foreach (var (key, handler) in _handlers) {
            if (!_passHandles.TryGetValue(key, out var handle))
                throw new InvalidOperationException($"Unknown pass '{key}'.");
            if (graph.TryGetPass(handle, out var pass))
                prepare[pass.ExecutionIndex] = handler.Value;
        }
        foreach (var pass in graph.Passes) {
            if (prepare[pass.ExecutionIndex] == null)
                throw new InvalidOperationException($"Missing handler for live pass '{pass.Name}'.");
        }
        return prepare;
    }

    private PassBindings[] PrepareBindings(CompiledRenderGraph graph)
    {
        try {
            ValidateImportedBindings(graph, _buffersIn, _texturesIn, _frameHandle);
            var prepare = CollectHandlers(graph);
            foreach (var (key, handle) in _bufferHandles) {
                var resource = graph.GetBuffer(handle);
                if (!resource.Lifetime.IsUsed) continue;
                var desc = Describe(resource);
                if (resource.IsImported) {
                    var buffer = _buffersIn[key].Value;
                    if (buffer.Id.Device != Device.Id || buffer.Desc.ByteLength != desc.ByteLength
                        || (buffer.Desc.Usage & desc.Usage) != desc.Usage)
                        throw new InvalidOperationException($"Incompatible buffer '{key}'.");
                }
                else if (!_ownedBuffers.ContainsKey(key)) {
                    _ownedBuffers.Add(key, Device.CreateBuffer(desc));
                }
                List<RenderGraphBufferRange>? initialized = resource.IsImported ? null : [];
                _boundBuffers[handle] = (Buffer(key), initialized);
                if (resource.IsExported && initialized != null)
                    _bufferExports.Add((initialized, new(0, desc.ByteLength), resource.Descriptor.Name));
            }
            foreach (var (key, handle) in _textureHandles) {
                if (handle == _frameHandle) continue;
                var resource = graph.GetTexture(handle);
                if (!resource.Lifetime.IsUsed) continue;
                var desc = Describe(resource);
                if (resource.IsImported) {
                    var texture = _texturesIn[key].Value;
                    if (texture.Id.Device != Device.Id || texture.Desc with { Usage = desc.Usage } != desc
                        || (texture.Desc.Usage & desc.Usage) != desc.Usage)
                        throw new InvalidOperationException($"Incompatible texture '{key}'.");
                }
                else if (!_ownedTextures.ContainsKey(key)) {
                    _ownedTextures.Add(key, Device.CreateTexture(desc));
                }
                var owner = resource.IsImported ? _texturesIn[key].Value : _ownedTextures[key];
                if (_frameHandle.IsValid && resource.IsImported)
                    (_textureImports ??= []).Add(owner.Id);
                var coverage = resource.IsImported && !resource.IsExported
                    ? null : new TextureCoverage(resource.IsImported);
                _boundTextures[handle] = new(owner.Id, owner.Desc, coverage);
            }
            ValidateImportAliases(graph);
            // Resizing can change pass liveness while leaving pipelines reusable.
            _passPipelines.Clear();
            foreach (var pipeline in _pipelines.Values) pipeline.Users = 0;
            var handlers = new PassBindings[prepare.Length];
            foreach (var pass in graph.Passes) {
                var index = pass.ExecutionIndex;
                handlers[index] = new(this, pass, prepare[index](this));
            }
            foreach (var pipeline in _pipelines.Values) {
                if (pipeline.Users != 0) continue;
                _pipelines.Remove(pipeline.Key);
                pipeline.Owner.Dispose();
            }
            return handlers;
        }
        catch {
            ReleaseResources();
            throw;
        }
    }

    private void ValidateImportAliases(CompiledRenderGraph graph)
    {
        if (_buffersIn.Count > 1)
            RenderGraphValidation.ValidateBufferAliases(graph, this, static (r, h) => r.Buffer(h).Owner.Id);
        if (_texturesIn.Count > 1)
            RenderGraphValidation.ValidateTextureAliases(graph, this, static (r, h) => r.Texture(h).Id);
    }

    private static BufferDesc Describe(CompiledRenderGraphBuffer buffer)
    {
        const RenderGraphBufferUsage supported = RenderGraphBufferUsage.CopySource | RenderGraphBufferUsage.CopyDestination
            | RenderGraphBufferUsage.Storage | RenderGraphBufferUsage.MapRead | RenderGraphBufferUsage.Indirect;
        var flags = buffer.Usage;
        if ((flags & ~supported) != 0)
            throw new NotSupportedException($"Unsupported portable buffer usage {flags}.");
        var usage = BufferUsage.None;
        if (flags.HasFlag(RenderGraphBufferUsage.CopySource)) usage |= BufferUsage.CopySrc;
        if (flags.HasFlag(RenderGraphBufferUsage.CopyDestination)) usage |= BufferUsage.CopyDst;
        if (flags.HasFlag(RenderGraphBufferUsage.Storage)) usage |= BufferUsage.Storage;
        if (flags.HasFlag(RenderGraphBufferUsage.Indirect)) usage |= BufferUsage.Indirect;
        if (flags.HasFlag(RenderGraphBufferUsage.MapRead)) usage |= BufferUsage.Readback;
        return new(buffer.Descriptor.Size, usage);
    }

    private static readonly (TextureUsage Device, RenderGraphTextureUsage Graph)[] s_TextureUsages = [
        (TextureUsage.Attachment, RenderGraphTextureUsage.RenderAttachment),
        (TextureUsage.Sampled, RenderGraphTextureUsage.TextureBinding),
        (TextureUsage.CopySrc, RenderGraphTextureUsage.CopySource),
        (TextureUsage.CopyDst, RenderGraphTextureUsage.CopyDestination)
    ];

    public static RenderGraphTextureUsage GraphUsage(TextureUsage usage)
    {
        var result = RenderGraphTextureUsage.None;
        foreach (var (device, graph) in s_TextureUsages) {
            if (usage.HasFlag(device)) result |= graph;
        }
        return result;
    }

    private static TextureDesc Describe(CompiledRenderGraphTexture texture)
    {
        var desc = texture.Descriptor;
        var flags = texture.Usage;
        var usage = TextureUsage.None;
        foreach (var (device, graph) in s_TextureUsages) {
            if (flags.HasFlag(graph)) usage |= device;
            flags &= ~graph;
        }
        if (desc.Dimension != RenderGraphTextureDimension.D2 || desc.SampleCount != 1 || flags != 0)
            throw new NotSupportedException($"Unsupported portable texture '{desc.Name}'.");
        var format = desc.Format switch {
            RenderGraphTextureFormat.RGBA8Unorm => Format.Rgba8Unorm,
            RenderGraphTextureFormat.BGRA8Unorm => Format.Bgra8Unorm,
            RenderGraphTextureFormat.RGBA16Float => Format.Rgba16Float,
            RenderGraphTextureFormat.Depth32Float => Format.Depth32Float,
            _ => throw new NotSupportedException($"Unsupported portable format {desc.Format}.")
        };
        return new(desc.Width, desc.Height, desc.DepthOrArrayLayers, desc.MipLevelCount, format, usage);
    }
}

internal sealed class TextureCoverage(bool imported)
{
    private readonly HashSet<Subresources> _changes = [];

    public void Reset() => _changes.Clear();

    public void Record(Subresources view, StoreOp store)
    {
        // Imports start valid. Graph-owned textures start empty.
        var tracked = imported ? StoreOp.Discard : StoreOp.Store;
        if (store == tracked) _changes.Add(view);
        else _changes.Remove(view);
    }

    public bool Contains(Subresources view)
    {
        // A sampled view may span several individually stored mips of one layer.
        for (uint mip = 0; mip < view.MipCount; mip++) {
            var single = view with { FirstMip = view.FirstMip + mip, MipCount = 1 };
            var valid = imported ? !_changes.Contains(single) : _changes.Contains(single);
            if (!valid) return false;
        }
        return true;
    }

    public bool IsComplete(TextureDesc desc)
        => imported ? _changes.Count == 0 : (ulong)_changes.Count == (ulong)desc.Mips * desc.Layers;
}
