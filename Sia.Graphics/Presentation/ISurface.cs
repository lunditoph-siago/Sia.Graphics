namespace Sia.Graphics;

/// <summary>The native window or canvas is no longer available. Reopen the surface before retrying.</summary>
public sealed class SurfaceLostException(string message, Exception? inner = null)
    : InvalidOperationException(message, inner);

public interface ISurface : IDisposable
{
    public IGraphicsDevice Device { get; }
    public SurfaceCapabilities GetCapabilities();
    public ISwapChain CreateSwapChain(SwapChainDesc desc = default);
}

/// <summary>Formats and modes are ordered by preference. Sizes are in framebuffer pixels.</summary>
public readonly record struct SurfaceCapabilities(
    ReadOnlyMemory<Format> Formats,
    ReadOnlyMemory<PresentMode> PresentModes,
    TextureUsage Usages,
    PixelSize MinSize,
    PixelSize MaxSize);

public enum PresentMode
{
    Auto,
    Fifo,
    Immediate,
    Mailbox
}
