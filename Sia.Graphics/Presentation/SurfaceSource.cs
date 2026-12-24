namespace Sia.Graphics;

/// <summary>Borrowed window handles. Keep the host alive until the surface has been released.</summary>
public abstract record SurfaceSource
{
    public sealed record Win32(nint Instance, nint Window) : SurfaceSource;
    public sealed record Xlib(nint Display, ulong Window) : SurfaceSource;
    public sealed record Wayland(nint Display, nint Surface) : SurfaceSource;
    public sealed record MetalLayer(nint Layer) : SurfaceSource;
    public sealed record Canvas(string Selector) : SurfaceSource;
}

public readonly record struct PixelSize(uint Width, uint Height)
{
    public bool IsEmpty => Width == 0 || Height == 0;
}
