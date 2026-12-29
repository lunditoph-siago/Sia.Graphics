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
                prepare[pass!.ExecutionIndex] = handler.Value;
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
                // GetExportedBuffer exposes the whole allocation, regardless of which commands wrote it.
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
                var coverage = resource.IsImported && !resource.IsExported
                    ? null : new TextureCoverage(resource.IsImported);
                _boundTextures[handle] = new(owner.Id, owner.Desc, coverage);
            }
            ValidateImportAliases(graph);
            // Recount live users after culling and format resolution. Resizing preserves matching pipelines.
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

    // Dependencies are tracked by handle. An export reads the entire allocation,
    // even when that handle has no live pass of its own.
    private void ValidateImportAliases(CompiledRenderGraph graph)
    {
        if (_buffersIn.Count > 1) {
            var imports = graph.Buffers.Where(static b => b.IsImported && b.Lifetime.IsUsed)
                .ToLookup(b => Buffer(b.Handle).Owner.Id, static b => b.Handle);
            ILookup<RenderGraphBufferHandle, RenderGraphBufferAccess>? uses = null;
            foreach (var (writer, alias) in AliasPairs(imports)) {
                uses ??= graph.Passes.SelectMany(static p => p.Buffers).ToLookup(static u => u.Buffer);
                var other = graph.GetBuffer(alias);
                foreach (var write in uses[writer]) {
                    if (write.Access == RenderGraphAccess.Read) continue;
                    if (other.IsExported || uses[alias].Any(u => RenderGraphValidation.Overlaps(write.Range, u.Range)))
                        throw new InvalidOperationException(
                            $"Conflicting buffer imports '{graph.GetName(writer)}' and '{graph.GetName(alias)}'.");
                }
            }
        }
        if (_texturesIn.Count > 1 || _frameHandle.IsValid && _texturesIn.Count != 0) {
            var imports = graph.Textures.Where(t => t.IsImported && t.Lifetime.IsUsed && t.Handle != _frameHandle)
                .ToLookup(t => Texture(t.Handle).Id, static t => t.Handle);
            if (_frameHandle.IsValid) _textureImports = imports;
            ILookup<RenderGraphTextureHandle, RenderGraphTextureAccess>? uses = null;
            foreach (var (writer, alias) in AliasPairs(imports)) {
                uses ??= graph.Passes.SelectMany(static p => p.Textures).ToLookup(static u => u.Texture);
                var other = graph.GetTexture(alias);
                foreach (var write in uses[writer]) {
                    if (write.Access == RenderGraphAccess.Read) continue;
                    if (other.IsExported || uses[alias].Any(u => RenderGraphValidation.Overlaps(
                        other.Descriptor.Format, write.Subresources, u.Subresources)))
                        throw new InvalidOperationException(
                            $"Conflicting texture imports '{graph.GetName(writer)}' and '{graph.GetName(alias)}'.");
                }
            }
        }
    }

    private static IEnumerable<(THandle Writer, THandle Other)> AliasPairs<TId, THandle>(ILookup<TId, THandle> imports)
        where THandle : struct, IEquatable<THandle>
    {
        foreach (var group in imports) {
            if (group.Count() == 1) continue;
            foreach (var writer in group) {
                foreach (var other in group) {
                    if (!writer.Equals(other)) yield return (writer, other);
                }
            }
        }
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

    internal static RenderGraphTextureUsage GraphUsage(TextureUsage usage)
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

// Graph-owned textures start empty. Imports start valid, so only discarded views need tracking.
internal sealed class TextureCoverage(bool imported)
{
    private readonly HashSet<Subresources> _changes = [];

    public void Reset() => _changes.Clear();

    public void Record(Subresources view, StoreOp store)
    {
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

    // Portable attachments address one aspect, mip and layer per store.
    public bool IsComplete(TextureDesc desc)
        => imported ? _changes.Count == 0 : (ulong)_changes.Count == (ulong)desc.Mips * desc.Layers;
}
