namespace Sia.Graphics;

/// <summary>One borrowed image per chain. Each acquisition gets a fresh generation in the reserved slot.</summary>
public abstract class SwapChain : ISwapChain
{
    private enum Lifetime { Open, Closed, Retry }

    private readonly Surface _surface;
    private TextureId _image;
    private bool _active;
    private Lifetime _lifetime;

    protected enum FrameDisposition
    {
        Discarded,
        Submitted,
        Presented
    }

    protected SwapChain(Surface surface, Format format, PresentMode mode, TextureUsage usage, int imageSlot)
    {
        _surface = surface;
        Format = format;
        PresentMode = mode;
        Usage = usage;
        _image = new(surface.Device.Id, imageSlot, 0);
    }

    public IGraphicsDevice Device => _surface.Device;
    public Format Format { get; }
    public PresentMode PresentMode { get; }
    public TextureUsage Usage { get; }
    protected internal bool Submitted { get; private set; }
    protected Ticket? LastSubmission { get; private set; }

    /// <summary>On success bind the native image to id until ReleaseImage. Leave no binding on failure.</summary>
    protected abstract FrameStatus AcquireImage(PixelSize size, TextureId id, out PixelSize actual);
    protected abstract FrameStatus PresentCore();
    protected abstract void ReleaseImage(FrameDisposition disposition);
    protected abstract ValueTask DisposeCoreAsync();

    public FrameStatus Acquire(PixelSize size, out SurfaceFrame frame)
    {
        frame = default;
        ObjectDisposedException.ThrowIf(_lifetime != Lifetime.Open, this);
        _surface.CheckIdle();
        if (_active)
            throw new InvalidOperationException("Finish the previous frame before acquiring another.");
        if (Device.IsLost) return FrameStatus.DeviceLost;
        if (size.IsEmpty) return FrameStatus.Skipped;

        var id = _image with { Generation = checked(_image.Generation + 1) };
        try {
            var status = AcquireImage(size, id, out var actual);
            if (status != FrameStatus.Success) return status;
            if (actual.IsEmpty) {
                ReleaseImage(FrameDisposition.Discarded);
                throw new InvalidOperationException("Received an empty swap chain image.");
            }
            _image = id;
            Submitted = false;
            _active = true;
            frame = new(this, id, Describe(actual));
            return FrameStatus.Success;
        }
        catch (SurfaceLostException) { return FrameStatus.SurfaceLost; }
        catch (DeviceLostException) { return FrameStatus.DeviceLost; }
    }

    protected TextureDesc Describe(PixelSize size) => new(size.Width, size.Height, 1, 1, Format, Usage);

    /// <summary>Record the submission that wrote the active image before returning its ticket to the caller.</summary>
    protected internal void OnSubmitted(Ticket ticket)
    {
        if (!_active || Submitted || ticket.Device != Device.Id || ticket.Value == 0)
            throw new InvalidOperationException("Expected a single submission for the current image.");
        LastSubmission = ticket;
        Submitted = true;
    }

    internal void Require(TextureId id)
    {
        if (!_active || id != _image)
            throw new InvalidOperationException("This frame has expired.");
    }

    internal FrameStatus Present(TextureId id, Ticket rendered)
    {
        Require(id);
        _surface.CheckIdle();
        if (!Submitted || rendered != LastSubmission)
            throw new ArgumentException("Expected the submission that rendered this frame.", nameof(rendered));

        var disposition = FrameDisposition.Submitted;
        try {
            if (Device.IsLost) return FrameStatus.DeviceLost;
            var status = PresentCore();
            if (status == FrameStatus.Success) disposition = FrameDisposition.Presented;
            return status;
        }
        catch (SurfaceLostException) { return FrameStatus.SurfaceLost; }
        catch (DeviceLostException) { return FrameStatus.DeviceLost; }
        finally {
            Release(disposition);
        }
    }

    internal void Discard(TextureId id)
    {
        if (!_active || id != _image) return;
        _surface.CheckIdle();
        Release(DiscardDisposition);
    }

    private FrameDisposition DiscardDisposition => Submitted ? FrameDisposition.Submitted : FrameDisposition.Discarded;

    private void Release(FrameDisposition disposition)
    {
        _active = false;
        Submitted = false;
        ReleaseImage(disposition);
    }

    public async ValueTask DisposeAsync()
    {
        if (_lifetime == Lifetime.Closed) return;
        _surface.CheckIdle();
        _lifetime = Lifetime.Closed;
        try {
            try {
                if (_active) Release(DiscardDisposition);
            }
            finally {
                if (LastSubmission is { } ticket)
                    await Device.Queue.WaitAsync(ticket);
            }
        }
        finally {
            try {
                await DisposeCoreAsync();
            }
            catch {
                // Keep the surface attached until the backend can retire its handles.
                _lifetime = Lifetime.Retry;
                throw;
            }
            _surface.Detach(this);
        }
    }
}
