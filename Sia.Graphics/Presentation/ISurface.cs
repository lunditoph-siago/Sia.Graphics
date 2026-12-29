namespace Sia.Graphics;

public sealed class SurfaceLostException(string message, Exception? inner = null)
    : InvalidOperationException(message, inner);

public interface ISurface : IDisposable
{
    public IGraphicsDevice Device { get; }
    public SurfaceCapabilities GetCapabilities();
    public ISwapChain CreateSwapChain(SwapChainDesc desc = default);
}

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
