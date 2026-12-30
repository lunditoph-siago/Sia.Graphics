namespace Sia.Graphics;

public abstract class SwapChain(
    Surface surface,
    Format format,
    PresentMode mode,
    TextureUsage usage,
    int imageSlot)
    : ISwapChain
{
    private enum Lifetime { Open, Closed, Retry }

    private TextureId _image = new(surface.Device.Id, imageSlot, 0);
    private bool _active;
    private Lifetime _lifetime;

    protected enum FrameDisposition
    {
        Discarded,
        Submitted,
        Presented
    }

    public IGraphicsDevice Device => surface.Device;
    public Format Format { get; } = format;
    public PresentMode PresentMode { get; } = mode;
    public TextureUsage Usage { get; } = usage;
    protected internal bool Submitted { get; private set; }
    protected Ticket? LastSubmission { get; private set; }

    protected abstract FrameStatus AcquireImage(
        PixelSize size,
        TextureId id,
        out PixelSize actual);
    protected abstract FrameStatus PresentImage();
    protected abstract void ReleaseImage(FrameDisposition disposition);
    protected abstract ValueTask ReleaseSwapChainAsync();

    public FrameStatus Acquire(PixelSize size, out SurfaceFrame frame)
    {
        frame = default;
        ObjectDisposedException.ThrowIf(_lifetime != Lifetime.Open, this);
        surface.CheckIdle();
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
        surface.CheckIdle();
        if (!Submitted || rendered != LastSubmission)
            throw new ArgumentException("Expected the submission that rendered this frame.", nameof(rendered));

        var disposition = FrameDisposition.Submitted;
        try {
            if (Device.IsLost) return FrameStatus.DeviceLost;
            var status = PresentImage();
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
        surface.CheckIdle();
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
        surface.CheckIdle();
        _lifetime = Lifetime.Closed;
        try {
            try {
                if (_active) Release(DiscardDisposition);
            }
            finally {
                if (LastSubmission is { } ticket)
                    await Device.WaitAsync(ticket);
            }
        }
        finally {
            try {
                await ReleaseSwapChainAsync();
            }
            catch {
                // Keep the surface attached until the backend can retire its handles.
                _lifetime = Lifetime.Retry;
                throw;
            }
            surface.Detach(this);
        }
    }
}
