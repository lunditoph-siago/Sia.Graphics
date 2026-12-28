using Sia.RenderGraph;
using Sia.Shader.Layout;

namespace Sia.Graphics.Reactive;

public delegate void RenderGraphPassHandler(RenderGraphPassContext context);

/// <summary>Scoped access to just the resources and commands declared by a live pass.</summary>
public readonly ref struct RenderGraphPassContext
{
    private readonly RenderGraphRegistry _registry;
    private readonly IBatch _batch;
    private readonly PassBindings _bindings;

    internal RenderGraphPassContext(RenderGraphRegistry registry, PassBindings bindings, IBatch batch)
        => (_registry, _bindings, _batch) = (registry, bindings, batch);

    public CompiledRenderGraphPass Pass => _bindings.Pass;

    public Slice<BufferId, T> GetBuffer<T>(RenderGraphBufferKey key)
        where T : unmanaged
    {
        var handle = _registry.GetBufferHandle(key);
        foreach (var use in Pass.Buffers) {
            if (use.Buffer == handle) return _registry.Buffer(key).Slice<T>();
        }
        throw new InvalidOperationException($"Pass '{Pass.Name}' did not declare buffer '{key}'.");
    }

    public TextureView<TextureId> GetTexture(RenderGraphTextureKey key, uint mip = 0, uint layer = 0)
    {
        var handle = _registry.GetTextureHandle(key);
        foreach (var use in Pass.Textures) {
            if (use.Texture != handle) continue;
            var texture = _registry.Texture(key);
            var aspect = texture.Desc.Format == Format.Depth32Float ? Aspect.Depth : Aspect.Color;
            var view = new TextureView<TextureId>(texture.Id, new(aspect, mip, 1, layer, 1));
            if (PassBindings.Contains(use.Subresources, view.Range)) return view;
        }
        throw new InvalidOperationException($"Pass '{Pass.Name}' did not declare that view of texture '{key}'.");
    }

    public void Copy(RenderGraphBufferKey source, RenderGraphBufferKey destination,
        ulong byteCount, ulong sourceByteOffset = 0, ulong destinationByteOffset = 0)
    {
        var from = GetBuffer<byte>(source).Subslice(sourceByteOffset, byteCount);
        var to = GetBuffer<byte>(destination).Subslice(destinationByteOffset, byteCount);
        _bindings.CheckBuffer(from, Access.Read, RenderGraphBufferUsage.CopySource);
        var initialized = _bindings.CheckBuffer(to, Access.Write, RenderGraphBufferUsage.CopyDestination);
        if (!_batch.TryCopy(out var copy)) throw new NotSupportedException("Copy unavailable.");
        copy.Copy(from, to);
        if (initialized != null)
            RenderGraphCompiler.BufferHistory.AddInitializedBufferRange(initialized, new(to.First, to.Length));
    }

    public void Dispatch<TArgs>(ComputePipeline<TArgs> pipeline, in TArgs args, Grid groups)
        where TArgs : struct, IBindings<BufferId, TextureId>
    {
        if (Pass.Kind != RenderGraphPassKind.Compute || !_batch.TryCompute(out var compute, _bindings))
            throw new InvalidOperationException("Dispatch requires a compute pass.");
        _bindings.BeginCommand();
        compute.Dispatch(pipeline, in args, groups);
        _bindings.CommitWrites();
    }

    public void DispatchIndirect<TArgs>(ComputePipeline<TArgs> pipeline, in TArgs args, Slice<BufferId, uint> groups)
        where TArgs : struct, IBindings<BufferId, TextureId>
    {
        if (Pass.Kind != RenderGraphPassKind.Compute || !_batch.TryCompute(out var compute, _bindings))
            throw new InvalidOperationException("Dispatch requires a compute pass.");
        _bindings.BeginCommand();
        _bindings.CheckBuffer(groups.AsBytes(), Access.Read, RenderGraphBufferUsage.Indirect);
        compute.DispatchIndirect(pipeline, in args, groups);
        // A zero grid is legal. An indirect write cannot establish initialization
        // of a previously unwritten range for a subsequent read.
    }

    public void Draw<TArgs>(in RenderTarget target, RenderPipeline<TArgs> pipeline, in TArgs args, DrawRange draw)
        where TArgs : struct, IBindings<BufferId, TextureId>
    {
        if (Pass.Kind != RenderGraphPassKind.Render || !_batch.TryRender(out var render, _bindings))
            throw new InvalidOperationException("Draw requires a render pass.");
        _bindings.BeginCommand();
        render.Draw(target, pipeline, in args, draw);
        _bindings.CommitWrites();
    }
}

internal sealed class PassBindings(RenderGraphRegistry registry, CompiledRenderGraphPass pass,
    RenderGraphPassHandler handler) : IBindingValidation
{
    private List<(List<RenderGraphBufferRange> Initialized, RenderGraphBufferRange Range)>? _writes;

    public CompiledRenderGraphPass Pass => pass;
    public RenderGraphPassHandler Handler => handler;

    public void BeginCommand() => _writes?.Clear();

    public void CommitWrites()
    {
        if (_writes == null) return;
        foreach (var (initialized, range) in _writes)
            RenderGraphCompiler.BufferHistory.AddInitializedBufferRange(initialized, range);
    }

    public void Storage<T>(int slot, in Slice<BufferId, T> view, Access access)
        where T : unmanaged
    {
        var bytes = view.AsBytes();
        var initialized = CheckBuffer(bytes, access, RenderGraphBufferUsage.Storage);
        if (initialized != null && access == Access.Write)
            (_writes ??= []).Add((initialized, new(bytes.First, bytes.Length)));
    }

    public void Texture(int slot, in TextureView<TextureId> view, Access access)
        => CheckTexture(view, access, RenderGraphTextureUsage.TextureBinding);

    public void Complete(ShaderLayout layout, RenderTarget? target, int resourceCount)
    {
        if (target is { } draw)
            CheckTexture(draw.Color, draw.Load == LoadOp.Load ? Access.ReadWrite : Access.Write,
                RenderGraphTextureUsage.RenderAttachment, draw.Store);
    }

    public List<RenderGraphBufferRange>? CheckBuffer(Slice<BufferId, byte> view, Access access, RenderGraphBufferUsage usage)
    {
        foreach (var use in Pass.Buffers) {
            if (!use.Usage.HasFlag(usage) || !Allows(use.Access, access)) continue;
            var (owner, initialized) = registry.Buffer(use.Buffer);
            if (owner.Id != view.Id || view.First < use.Range.Offset) continue;
            var end = use.Range.ExtendsToEnd ? owner.Desc.ByteLength : checked(use.Range.Offset + use.Range.Size);
            if (view.First > end || view.Length > end - view.First) continue;
            if (initialized != null && access != Access.Write &&
                !RenderGraphCompiler.BufferHistory.IsBufferCovered(initialized, new(view.First, view.Length)))
                throw new InvalidOperationException($"Pass '{Pass.Name}' reads uninitialized storage in this execution.");
            return initialized;
        }
        throw new InvalidOperationException($"Pass '{Pass.Name}' did not declare this {usage} buffer access.");
    }

    private void CheckTexture(TextureView<TextureId> view, Access access, RenderGraphTextureUsage usage,
        StoreOp? store = null)
    {
        foreach (var use in Pass.Textures) {
            if (!use.Usage.HasFlag(usage) || !Allows(use.Access, access) || store != null && use.Store != store) continue;
            var owner = registry.Texture(use.Texture);
            if (owner.Id == view.Id && Contains(use.Subresources, view.Range)) return;
        }
        throw new InvalidOperationException($"Pass '{Pass.Name}' did not declare this {usage} texture access.");
    }

    private static bool Allows(RenderGraphAccess declared, Access access)
        => declared == RenderGraphAccess.ReadWrite || declared == RenderGraphAccess.Read && access == Access.Read
            || declared == RenderGraphAccess.Write && access == Access.Write;

    public static bool Contains(RenderGraphTextureSubresourceRange range, Subresources view)
        => range.Contains(new(view.FirstMip, view.MipCount, view.FirstLayer, view.LayerCount,
            view.Aspect == Aspect.Depth ? RenderGraphTextureAspect.DepthOnly : RenderGraphTextureAspect.All));
}
