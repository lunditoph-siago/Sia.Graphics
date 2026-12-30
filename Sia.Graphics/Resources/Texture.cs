namespace Sia.Graphics;

public enum Format
{
    Rgba8Unorm,
    Bgra8Unorm,
    Rgba16Float,
    Depth32Float
}

public enum Aspect
{
    Color,
    Depth
}

[Flags]
public enum TextureUsage
{
    None = 0,
    Sampled = 1,
    Attachment = 2,
    CopySrc = 4,
    CopyDst = 8
}

public readonly record struct TextureId(
    DeviceId Device,
    int Slot,
    uint Generation);

public readonly record struct TextureDesc(
    uint Width,
    uint Height,
    uint Layers,
    uint Mips,
    Format Format,
    TextureUsage Usage);

public readonly record struct Subresources(
    Aspect Aspect,
    uint FirstMip = 0,
    uint MipCount = 1,
    uint FirstLayer = 0,
    uint LayerCount = 1);

public readonly record struct TextureView<TId>(TId Id, Subresources Range);

public interface ITextureOwner : IDisposable
{
    public TextureId Id { get; }
    public TextureDesc Desc { get; }
}

public enum Filter
{
    Nearest,
    Linear
}

public enum AddressMode
{
    Clamp,
    Repeat
}

public readonly record struct SamplerDesc(
    Filter Filter,
    AddressMode U = AddressMode.Clamp,
    AddressMode V = AddressMode.Clamp);
