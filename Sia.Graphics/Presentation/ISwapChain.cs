namespace Sia.Graphics;

/// <summary>Attachment is always requested. Other usages must be supported by the surface.</summary>
public readonly record struct SwapChainDesc(
    Format? Format = null,
    PresentMode PresentMode = PresentMode.Auto,
    TextureUsage Usage = TextureUsage.None);

public enum FrameStatus
{
    Skipped,
    Success,
    RecreateSwapChain,
    SurfaceLost,
    DeviceLost
}

public sealed class DeviceLostException(string message, Exception? inner = null)
    : InvalidOperationException(message, inner);

public interface ISwapChain : IAsyncDisposable
{
    public IGraphicsDevice Device { get; }
    public Format Format { get; }
    public PresentMode PresentMode { get; }

    /// <summary>Only Success returns a frame. Dispose it before acquiring another.</summary>
    public FrameStatus Acquire(PixelSize size, out SurfaceFrame frame);
}
