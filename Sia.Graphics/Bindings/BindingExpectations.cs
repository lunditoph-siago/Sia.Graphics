using System.Collections.Immutable;
using Sia.Shader.Layout;

namespace Sia.Graphics;

public abstract record ExpectedBinding(int Slot, Access Access);

public sealed record ExpectedBuffer(int Slot, Access Access, Slice<BufferId, byte> Bytes, Type ElementType)
    : ExpectedBinding(Slot, Access);

public sealed record ExpectedTexture(int Slot, Access Access, TextureView<TextureId> View)
    : ExpectedBinding(Slot, Access);

/// <summary>Additional pass constraints applied during the device's single visit to the bindings.</summary>
public interface IBindingValidation
{
    public void Storage<T>(int slot, in Slice<BufferId, T> view, Access access) where T : unmanaged;
    public void Texture(int slot, in TextureView<TextureId> view, Access access);
    public void Complete(ShaderLayout layout, RenderTarget? target, int resourceCount);
}

public sealed record BindingExpectations(
    ShaderLayout Layout,
    ImmutableArray<ExpectedBinding> Resources,
    RenderTarget? Target = null) : IBindingValidation
{
    private ExpectedBinding Resource(int slot, Access access)
    {
        foreach (var resource in Resources.AsSpan()) {
            if (resource?.Slot == slot && resource.Access == access) return resource;
        }
        throw new ArgumentException($"Unexpected resource or access at slot {slot}.");
    }

    void IBindingValidation.Storage<T>(int slot, in Slice<BufferId, T> view, Access access)
    {
        if (Resource(slot, access) is not ExpectedBuffer buffer || buffer.Bytes != view.AsBytes()
            || buffer.ElementType != typeof(T))
            throw new ArgumentException($"Storage differs from the declared resource at slot {slot}.");
    }

    void IBindingValidation.Texture(int slot, in TextureView<TextureId> view, Access access)
    {
        if (Resource(slot, access) is not ExpectedTexture texture || texture.View != view)
            throw new ArgumentException($"Texture differs from the declared resource at slot {slot}.");
    }

    void IBindingValidation.Complete(ShaderLayout layout, RenderTarget? target, int resourceCount)
    {
        if (Layout is null || !Layout.Matches(layout) || Target != target || Resources.AsSpan().Length != resourceCount)
            throw new ArgumentException("Layout, attachment or resource count differs from the declared pass.");
    }
}
