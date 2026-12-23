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
        foreach (var key in _buffersIn.Keys) {
            if (!_importedBuffers.ContainsKey(key))
                throw new InvalidOperationException($"Buffer '{key}' is not an import.");
        }
        foreach (var key in _texturesIn.Keys) {
            if (!_importedTextures.ContainsKey(key))
                throw new InvalidOperationException($"Texture '{key}' is not an import.");
        }
        return prepare;
    }

    private PassBindings[] PrepareBindings(CompiledRenderGraph graph)
    {
        try {
            var prepare = CollectHandlers(graph);
            foreach (var (key, handle) in _bufferHandles) {
                var resource = graph.GetBuffer(handle);
                if (!resource.Lifetime.IsUsed) continue;
                var desc = Describe(resource);
                if (resource.IsImported) {
                    if (!_buffersIn.TryGetValue(key, out var buffer) || buffer.Value.Id.Device != Device.Id
                        || buffer.Value.Desc.ByteLength != desc.ByteLength || (buffer.Value.Desc.Usage & desc.Usage) != desc.Usage)
                        throw new InvalidOperationException($"Missing or incompatible buffer '{key}'.");
                }
                else if (!_ownedBuffers.ContainsKey(key)) {
                    _ownedBuffers.Add(key, Device.CreateBuffer(desc));
                }
                _boundBuffers[handle] = Buffer(key);
            }
            foreach (var (key, handle) in _textureHandles) {
                if (handle == _frameHandle) continue;
                var resource = graph.GetTexture(handle);
                if (!resource.Lifetime.IsUsed) continue;
                var desc = Describe(resource);
                if (resource.IsImported) {
                    if (!_texturesIn.TryGetValue(key, out var texture) || texture.Value.Id.Device != Device.Id
                        || texture.Value.Desc with { Usage = desc.Usage } != desc || (texture.Value.Desc.Usage & desc.Usage) != desc.Usage)
                        throw new InvalidOperationException($"Missing or incompatible texture '{key}'.");
                }
                else if (!_ownedTextures.ContainsKey(key)) {
                    _ownedTextures.Add(key, Device.CreateTexture(desc));
                }
                var owner = resource.IsImported ? _texturesIn[key].Value : _ownedTextures[key];
                _boundTextures[handle] = (owner.Id, owner.Desc);
            }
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

    private static BufferDesc Describe(CompiledRenderGraphBuffer buffer)
    {
        const RenderGraphBufferUsage supported = RenderGraphBufferUsage.CopySource | RenderGraphBufferUsage.CopyDestination
            | RenderGraphBufferUsage.Storage | RenderGraphBufferUsage.MapRead;
        var flags = buffer.Usage;
        if ((flags & ~supported) != 0)
            throw new NotSupportedException($"Unsupported portable buffer usage {flags}.");
        var usage = BufferUsage.None;
        if (flags.HasFlag(RenderGraphBufferUsage.CopySource)) usage |= BufferUsage.CopySrc;
        if (flags.HasFlag(RenderGraphBufferUsage.CopyDestination)) usage |= BufferUsage.CopyDst;
        if (flags.HasFlag(RenderGraphBufferUsage.Storage)) usage |= BufferUsage.Storage;
        if (flags.HasFlag(RenderGraphBufferUsage.MapRead)) usage |= BufferUsage.Readback;
        return new(buffer.Descriptor.Size, usage);
    }

    private static TextureDesc Describe(CompiledRenderGraphTexture texture)
    {
        var desc = texture.Descriptor;
        var flags = texture.Usage;
        const RenderGraphTextureUsage supported = RenderGraphTextureUsage.RenderAttachment | RenderGraphTextureUsage.TextureBinding
            | RenderGraphTextureUsage.CopySource | RenderGraphTextureUsage.CopyDestination;
        if (desc.Dimension != RenderGraphTextureDimension.D2 || desc.SampleCount != 1 || (flags & ~supported) != 0)
            throw new NotSupportedException($"Unsupported portable texture '{desc.Name}'.");
        var format = desc.Format switch {
            RenderGraphTextureFormat.RGBA8Unorm => Format.Rgba8Unorm,
            RenderGraphTextureFormat.BGRA8Unorm => Format.Bgra8Unorm,
            RenderGraphTextureFormat.RGBA16Float => Format.Rgba16Float,
            RenderGraphTextureFormat.Depth32Float => Format.Depth32Float,
            _ => throw new NotSupportedException($"Unsupported portable format {desc.Format}.")
        };
        var usage = TextureUsage.None;
        if (flags.HasFlag(RenderGraphTextureUsage.RenderAttachment)) usage |= TextureUsage.Attachment;
        if (flags.HasFlag(RenderGraphTextureUsage.TextureBinding)) usage |= TextureUsage.Sampled;
        if (flags.HasFlag(RenderGraphTextureUsage.CopySource)) usage |= TextureUsage.CopySrc;
        if (flags.HasFlag(RenderGraphTextureUsage.CopyDestination)) usage |= TextureUsage.CopyDst;
        return new(desc.Width, desc.Height, desc.DepthOrArrayLayers, desc.MipLevelCount, format, usage);
    }
}
