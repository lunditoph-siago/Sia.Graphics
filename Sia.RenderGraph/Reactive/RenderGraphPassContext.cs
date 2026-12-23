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
            if (PassBindings.Contains(use.Subresources, view.Range, texture.Desc)) return view;
        }
        throw new InvalidOperationException($"Pass '{Pass.Name}' did not declare that view of texture '{key}'.");
    }

    public void Copy(RenderGraphBufferKey source, RenderGraphBufferKey destination,
        ulong byteCount, ulong sourceByteOffset = 0, ulong destinationByteOffset = 0)
    {
        var from = GetBuffer<byte>(source).Subslice(sourceByteOffset, byteCount);
        var to = GetBuffer<byte>(destination).Subslice(destinationByteOffset, byteCount);
        _bindings.CheckBuffer(from, Access.Read, RenderGraphBufferUsage.CopySource);
        _bindings.CheckBuffer(to, Access.Write, RenderGraphBufferUsage.CopyDestination);
        if (!_batch.TryCopy(out var copy)) throw new NotSupportedException("Copy unavailable.");
        copy.Copy(from, to);
    }

    public void Dispatch<TArgs>(ComputePipeline<TArgs> pipeline, in TArgs args, Grid groups)
        where TArgs : struct, IBindings<BufferId, TextureId>
    {
        if (Pass.Kind != RenderGraphPassKind.Compute || !_batch.TryCompute(out var compute, _bindings))
            throw new InvalidOperationException("Dispatch requires a compute pass.");
        compute.Dispatch(pipeline, in args, groups);
    }

    public void Draw<TArgs>(in RenderTarget target, RenderPipeline<TArgs> pipeline, in TArgs args, DrawRange draw)
        where TArgs : struct, IBindings<BufferId, TextureId>
    {
        if (Pass.Kind != RenderGraphPassKind.Render || !_batch.TryRender(out var render, _bindings))
            throw new InvalidOperationException("Draw requires a render pass.");
        render.Draw(target, pipeline, in args, draw);
    }
}

internal sealed class PassBindings(RenderGraphRegistry registry, CompiledRenderGraphPass pass,
    RenderGraphPassHandler handler) : IBindingValidation
{
    public CompiledRenderGraphPass Pass => pass;
    public RenderGraphPassHandler Handler => handler;

    public void Storage<T>(int slot, in Slice<BufferId, T> view, Access access)
        where T : unmanaged
        => CheckBuffer(view.AsBytes(), access, RenderGraphBufferUsage.Storage);

    public void Texture(int slot, in TextureView<TextureId> view, Access access)
        => CheckTexture(view, access, RenderGraphTextureUsage.TextureBinding);

    public void Complete(ShaderLayout layout, RenderTarget? target, int resourceCount)
    {
        if (target is { } draw)
            CheckTexture(draw.Color, draw.Load == LoadOp.Load ? Access.ReadWrite : Access.Write,
                RenderGraphTextureUsage.RenderAttachment);
    }

    public void CheckBuffer(Slice<BufferId, byte> view, Access access, RenderGraphBufferUsage usage)
    {
        foreach (var use in Pass.Buffers) {
            if (!use.Usage.HasFlag(usage) || !Allows(use.Access, access)) continue;
            var owner = registry.Buffer(use.Buffer);
            if (owner.Id != view.Id || view.First < use.Range.Offset) continue;
            var end = use.Range.ExtendsToEnd ? owner.Desc.ByteLength : checked(use.Range.Offset + use.Range.Size);
            if (view.First <= end && view.Length <= end - view.First) return;
        }
        throw new InvalidOperationException($"Pass '{Pass.Name}' did not declare this {usage} buffer access.");
    }

    private void CheckTexture(TextureView<TextureId> view, Access access, RenderGraphTextureUsage usage)
    {
        foreach (var use in Pass.Textures) {
            if (!use.Usage.HasFlag(usage) || !Allows(use.Access, access)) continue;
            var owner = registry.Texture(use.Texture);
            if (owner.Id == view.Id && Contains(use.Subresources, view.Range, owner.Desc)) return;
        }
        throw new InvalidOperationException($"Pass '{Pass.Name}' did not declare this {usage} texture access.");
    }

    private static bool Allows(RenderGraphAccess declared, Access access)
        => declared == RenderGraphAccess.ReadWrite || declared == RenderGraphAccess.Read && access == Access.Read
            || declared == RenderGraphAccess.Write && access == Access.Write;

    public static bool Contains(RenderGraphTextureSubresourceRange range, Subresources view, TextureDesc desc)
        => view.FirstMip >= range.BaseMipLevel && view.FirstLayer >= range.BaseArrayLayer
            && (ulong)view.FirstMip + view.MipCount <= (range.MipLevelCount == 0 ? desc.Mips : range.BaseMipLevel + range.MipLevelCount)
            && (ulong)view.FirstLayer + view.LayerCount <= (range.ArrayLayerCount == 0 ? desc.Layers : range.BaseArrayLayer + range.ArrayLayerCount);
}
