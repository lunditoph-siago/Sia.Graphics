using Sia.Shader.Layout;

namespace Sia.Graphics;

public enum Access
{
    Read,
    Write,
    ReadWrite
}

public interface IBindings<TBufferId, TTextureId>
{
    public static abstract ShaderLayout Layout { get; }

    public void Visit<TSink>(scoped ref TSink sink)
        where TSink : IBindingSink<TBufferId, TTextureId>, allows ref struct;
}

public delegate void ConstantPacker<T>(in T value, scoped Span<byte> destination)
    where T : unmanaged;

public interface IBindingSink<TBufferId, TTextureId>
{
    public void Storage<T>(int slot, in Slice<TBufferId, T> view, Access access)
        where T : unmanaged;

    public void Texture(int slot, in TextureView<TTextureId> view, Access access);

    public void Sampler(int slot, in SamplerDesc desc);

    public void Constants<T>(int slot, in T data, ConstantPacker<T> pack)
        where T : unmanaged;
}
