using Sia.RenderGraph;
using Sia.Shader.Layout;

namespace Sia.Graphics.Reactive;

public delegate void RenderGraphPassHandler(RenderGraphPassContext context);

public readonly ref struct RenderGraphPassContext
{
    private readonly RenderGraphRegistry _registry;
    private readonly IBatch _batch;
    private readonly PassBindings _bindings;

    internal RenderGraphPassContext(
        RenderGraphRegistry registry,
        IBatch batch,
        PassBindings bindings)
        => (_registry, _batch, _bindings) = (registry, batch, bindings);

    public CompiledRenderGraphPass Pass => _bindings.Pass;

    public Slice<BufferId, T> GetBuffer<T>(RenderGraphBufferKey key)
        where T : unmanaged
    {
        var handle = _registry.GetBufferHandle(key);
        var buffers = Pass.Buffers;
        for (var i = 0; i < buffers.Count; i++) {
            if (buffers[i].Buffer == handle) return _registry.Buffer(handle).Owner.Slice<T>();
        }
        throw new InvalidOperationException($"Pass '{Pass.Name}' did not declare buffer '{key}'.");
    }

    public TextureView<TextureId> GetTexture(
        RenderGraphTextureKey key,
        uint mip = 0,
        uint layer = 0)
    {
        var handle = _registry.GetTextureHandle(key);
        var textures = Pass.Textures;
        for (var i = 0; i < textures.Count; i++) {
            var use = textures[i];
            if (use.Texture != handle) continue;
            var texture = _registry.Texture(handle);
            var aspect = texture.Desc.Format == Format.Depth32Float ? Aspect.Depth : Aspect.Color;
            var view = new TextureView<TextureId>(texture.Id, new(aspect, mip, 1, layer, 1));
            if (PassBindings.Contains(use.Subresources, view.Range)) return view;
        }
        throw new InvalidOperationException($"Pass '{Pass.Name}' did not declare that view of texture '{key}'.");
    }

    public void Copy(
        RenderGraphBufferKey source,
        RenderGraphBufferKey destination,
        ulong byteCount,
        ulong sourceByteOffset = 0,
        ulong destinationByteOffset = 0)
    {
        var from = GetBuffer<byte>(source).Subslice(sourceByteOffset, byteCount);
        var to = GetBuffer<byte>(destination).Subslice(destinationByteOffset, byteCount);
        _bindings.CheckBuffer(from, Access.Read, RenderGraphBufferUsage.CopySource);
        var initialized = _bindings.CheckBuffer(to, Access.Write, RenderGraphBufferUsage.CopyDestination);
        _batch.Copy(from, to);
        if (initialized != null)
            RenderGraphCompiler.BufferHistory.AddInitializedBufferRange(initialized, new(to.First, to.Length));
    }

    public void Dispatch<TArgs>(
        IComputePipeline<TArgs> pipeline,
        in TArgs args,
        Grid groups,
        params ReadOnlySpan<RenderGraphBufferKey> fullyWritten)
        where TArgs : struct, IBindings<BufferId, TextureId>
    {
        _bindings.BeginCommand(RenderGraphPassKind.Compute, fullyWritten);
        _batch.Dispatch(pipeline, args, groups, expected: _bindings);
        // Only a nonempty dispatch can satisfy the caller's full-slice write guarantee.
        if (groups.X != 0 && groups.Y != 0 && groups.Z != 0) _bindings.CommitWrites();
    }

    public void DispatchIndirect<TArgs>(
        IComputePipeline<TArgs> pipeline,
        in TArgs args,
        Slice<BufferId, uint> groups)
        where TArgs : struct, IBindings<BufferId, TextureId>
    {
        _bindings.BeginCommand(RenderGraphPassKind.Compute);
        _bindings.CheckBuffer(groups.AsBytes(), Access.Read, RenderGraphBufferUsage.Indirect);
        _batch.DispatchIndirect(pipeline, args, groups, expected: _bindings);
        // An indirect grid can be empty, so it cannot establish storage coverage.
    }

    public void Draw<TArgs>(
        in RenderTarget target,
        IRenderPipeline<TArgs> pipeline,
        in TArgs args,
        DrawRange draw)
        where TArgs : struct, IBindings<BufferId, TextureId>
    {
        var attachment = target;
        _bindings.BeginCommand(RenderGraphPassKind.Render);
        _batch.Draw(attachment, pipeline, in args, draw, expected: _bindings);
        // Even a nonempty draw may leave storage untouched.
        _bindings.CommitAttachment(attachment);
    }
}

internal sealed class PassBindings(
    RenderGraphRegistry registry,
    CompiledRenderGraphPass pass,
    RenderGraphPassHandler handler)
    : IBindingValidation
{
    private List<(RenderGraphBufferHandle Buffer, RenderGraphBufferRange Range)>? _writes;
    private TextureCoverage? _attachment;

    public CompiledRenderGraphPass Pass => pass;

    public void Execute(IBatch batch)
    {
        try {
            handler(new(registry, batch, this));
        }
        finally {
            _attachment = null;
            _writes?.Clear();
        }
    }

    public void BeginCommand(
        RenderGraphPassKind kind,
        ReadOnlySpan<RenderGraphBufferKey> fullyWritten = default)
    {
        if (Pass.Kind != kind)
            throw new InvalidOperationException(kind == RenderGraphPassKind.Compute
                ? "Dispatch requires a compute pass."
                : "Draw requires a render pass.");
        _attachment = null;
        _writes?.Clear();
        for (var i = 0; i < fullyWritten.Length; i++) {
            var key = fullyWritten[i];
            if (fullyWritten[..i].Contains(key))
                throw new ArgumentException($"Duplicate full write for '{key}'.", nameof(fullyWritten));
            (_writes ??= []).Add((registry.GetBufferHandle(key), default));
        }
    }

    public void CommitAttachment(in RenderTarget target)
        => _attachment?.Record(target.Color.Range, target.Store);

    public void CommitWrites()
    {
        if (_writes == null) return;
        foreach (var (buffer, range) in _writes) {
            if (range.Size != 0 && registry.Buffer(buffer).Initialized is { } initialized)
                RenderGraphCompiler.BufferHistory.AddInitializedBufferRange(initialized, range);
        }
    }

    public void Storage<T>(int slot, in Slice<BufferId, T> view, Access access)
        where T : unmanaged
        => CheckBuffer(view.AsBytes(), access, RenderGraphBufferUsage.Storage);

    public void Texture(int slot, in TextureView<TextureId> view, Access access)
        => CheckTexture(view, access, RenderGraphTextureUsage.TextureBinding);

    public void Complete(ShaderLayout layout, RenderTarget? target, int resourceCount)
    {
        // Validate before recording. Commit coverage only after a successful dispatch.
        if (_writes != null) {
            foreach (var (_, range) in _writes) {
                if (range.Size == 0)
                    throw new InvalidOperationException($"Pass '{Pass.Name}' promised a full write without a write-only binding.");
            }
        }
        if (target is { } draw)
            _attachment = CheckTexture(
                draw.Color,
                draw.Load == LoadOp.Load ? Access.ReadWrite : Access.Write,
                RenderGraphTextureUsage.RenderAttachment,
                draw.Store);
    }

    public List<RenderGraphBufferRange>? CheckBuffer(
        Slice<BufferId, byte> view,
        Access access,
        RenderGraphBufferUsage usage)
    {
        var buffers = Pass.Buffers;
        for (var index = 0; index < buffers.Count; index++) {
            var use = buffers[index];
            if (!use.Usage.HasFlag(usage) || !Allows(use.Access, access)) continue;
            var (owner, initialized) = registry.Buffer(use.Buffer);
            if (owner.Id != view.Id || view.First < use.Range.Offset) continue;
            var end = use.Range.ExtendsToEnd ? owner.Desc.ByteLength : checked(use.Range.Offset + use.Range.Size);
            if (view.First > end || view.Length > end - view.First) continue;
            if (initialized != null && access != Access.Write &&
                !RenderGraphCompiler.BufferHistory.IsBufferCovered(initialized, new(view.First, view.Length)))
                throw new InvalidOperationException($"Pass '{Pass.Name}' reads uninitialized buffer data in this execution.");
            if (usage == RenderGraphBufferUsage.Storage && access == Access.Write && _writes != null) {
                for (var i = 0; i < _writes.Count; i++) {
                    if (_writes[i].Buffer != use.Buffer) continue;
                    if (_writes[i].Range.Size != 0)
                        throw new InvalidOperationException($"Pass '{Pass.Name}' requires a single binding for a full write.");
                    _writes[i] = (use.Buffer, new(view.First, view.Length));
                    break;
                }
            }
            return initialized;
        }
        throw new InvalidOperationException($"Pass '{Pass.Name}' did not declare this {usage} buffer access.");
    }

    private TextureCoverage? CheckTexture(
        TextureView<TextureId> view,
        Access access,
        RenderGraphTextureUsage usage,
        StoreOp? store = null)
    {
        var textures = Pass.Textures;
        for (var index = 0; index < textures.Count; index++) {
            var use = textures[index];
            if (!use.Usage.HasFlag(usage) || !Allows(use.Access, access) || store != null && use.Store != store) continue;
            var owner = registry.Texture(use.Texture);
            if (owner.Id != view.Id || !Contains(use.Subresources, view.Range)) continue;
            if (access != Access.Write && owner.Coverage is { } coverage && !coverage.Contains(view.Range))
                throw new InvalidOperationException($"Pass '{Pass.Name}' reads uninitialized texture data in this execution.");
            return owner.Coverage;
        }
        throw new InvalidOperationException($"Pass '{Pass.Name}' did not declare this {usage} texture access.");
    }

    private static bool Allows(RenderGraphAccess declared, Access access)
        => declared == RenderGraphAccess.ReadWrite || declared == RenderGraphAccess.Read && access == Access.Read
            || declared == RenderGraphAccess.Write && access == Access.Write;

    public static bool Contains(RenderGraphTextureSubresourceRange range, Subresources view)
        => range.Contains(new(
            view.FirstMip,
            view.MipCount,
            view.FirstLayer,
            view.LayerCount,
            view.Aspect == Aspect.Depth ? RenderGraphTextureAspect.DepthOnly : RenderGraphTextureAspect.All));
}
