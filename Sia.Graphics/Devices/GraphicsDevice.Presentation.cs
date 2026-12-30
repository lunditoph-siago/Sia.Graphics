namespace Sia.Graphics;

internal interface ISurfaceDevice
{
    public void CheckIdle();
    public void AttachSurface();
    public void DetachSurface();
}

public abstract partial class GraphicsDevice<TBuffer, TCommands, TTexture> : ISurfaceDevice
{
    private int _surfaceCount;

    void ISurfaceDevice.CheckIdle() => CheckIdle();
    void ISurfaceDevice.AttachSurface() => ++_surfaceCount;
    void ISurfaceDevice.DetachSurface() => --_surfaceCount;

    protected static TSurface AttachSurface<TSurface>(TSurface surface)
        where TSurface : Surface
    {
        surface.Attach();
        return surface;
    }

    protected abstract class SwapChainBase : SwapChain
    {
        private readonly GraphicsDevice<TBuffer, TCommands, TTexture> _device;
        private readonly TextureOwner _image;

        protected SwapChainBase(
            Surface surface,
            Format format,
            PresentMode mode,
            TextureUsage usage)
            : this((GraphicsDevice<TBuffer, TCommands, TTexture>)surface.Device, surface, format, mode, usage) { }

        private SwapChainBase(
            GraphicsDevice<TBuffer, TCommands, TTexture> device,
            Surface surface,
            Format format,
            PresentMode mode,
            TextureUsage usage)
            : base(surface, format, mode, usage, checked(++device._nextSlot))
        {
            _device = device;
            _image = new(device, this);
        }

        protected abstract FrameStatus AcquireTexture(
            PixelSize size,
            out TTexture texture,
            out PixelSize actual);
        protected abstract void ReleaseAcquiredTexture(FrameDisposition disposition);

        protected internal virtual void PrepareForRender(TCommands commands) { }
        protected internal virtual void PrepareForPresent(TCommands commands) { }

        protected sealed override FrameStatus AcquireImage(
            PixelSize size,
            TextureId id,
            out PixelSize actual)
        {
            var status = AcquireTexture(size, out var texture, out actual);
            if (status != FrameStatus.Success) return status;
            try {
                _image.Id = id;
                _image.Texture = texture;
                _image.Desc = Describe(actual);
                _device._textures.Add(id.Slot, _image);
                return status;
            }
            catch {
                _image.Texture = default!;
                ReleaseAcquiredTexture(FrameDisposition.Discarded);
                throw;
            }
        }

        protected sealed override void ReleaseImage(FrameDisposition disposition)
        {
            _device._textures.Remove(_image.Id.Slot);
            _image.Texture = default!;
            ReleaseAcquiredTexture(disposition);
        }
    }
}
