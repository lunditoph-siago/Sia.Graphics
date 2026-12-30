namespace Sia.Graphics;

public abstract class Surface : ISurface
{
    private readonly ISurfaceDevice? _owner;
    private bool _attached;
    private bool _disposed;
    private SwapChain? _chain;

    protected Surface(IGraphicsDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);
        Device = device;
        _owner = device as ISurfaceDevice;
        CheckAvailable();
    }

    public IGraphicsDevice Device { get; }

    protected abstract SurfaceCapabilities QueryCapabilities();
    protected abstract SwapChain OpenSwapChain(Format format, PresentMode mode, TextureUsage usage);
    protected abstract void ReleaseSurface();

    internal void Attach()
    {
        if (_attached) return;
        ObjectDisposedException.ThrowIf(_disposed, this);
        _owner?.AttachSurface();
        _attached = true;
    }

    public SurfaceCapabilities GetCapabilities()
    {
        CheckAvailable();
        Attach();
        return QueryCapabilities();
    }

    public ISwapChain CreateSwapChain(SwapChainDesc desc = default)
    {
        CheckAvailable();
        Attach();
        if (_chain != null)
            throw new InvalidOperationException("Dispose the existing swap chain before replacing it.");

        var caps = QueryCapabilities();
        var formats = caps.Formats.Span;
        var modes = caps.PresentModes.Span;
        if (formats.IsEmpty || modes.IsEmpty)
            throw new NotSupportedException("The surface has no compatible presentation configuration.");

        var format = desc.Format ?? formats[0];
        var mode = desc.PresentMode == PresentMode.Auto ? modes[0] : desc.PresentMode;
        var usage = desc.Usage | TextureUsage.Attachment;
        if (format == Format.Depth32Float || !formats.Contains(format)
            || mode == PresentMode.Auto || !modes.Contains(mode) || (usage & ~caps.Usages) != 0)
            throw new NotSupportedException($"Unsupported swap chain configuration: {format}, {mode}, {usage}.");
        return _chain = OpenSwapChain(format, mode, usage);
    }

    private void CheckAvailable()
    {
        CheckIdle();
        if (Device.IsLost) throw new DeviceLostException("The graphics device was lost.");
    }

    internal void CheckIdle()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        try {
            _owner?.CheckIdle();
        }
        catch (DeviceLostException) when (Device.IsLost) {
            // Presentation reports device loss. Disposal can still release the handles.
        }
    }

    internal void Detach(SwapChain chain)
    {
        if (_chain == chain) _chain = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        CheckIdle();
        if (_chain != null)
            throw new InvalidOperationException("Dispose the swap chain before disposing its surface.");
        _disposed = true;
        if (_attached) _owner?.DetachSurface();
        ReleaseSurface();
    }
}
