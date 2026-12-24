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

    /// <summary>Register a fully constructed surface before returning it to the caller.</summary>
    protected static TSurface AttachSurface<TSurface>(TSurface surface)
        where TSurface : Surface
    {
        surface.Attach();
        return surface;
    }

    /// <summary>Bind the borrowed image to the device's texture table for this generation only.</summary>
    protected abstract class SwapChainBase : SwapChain
    {
        private readonly GraphicsDevice<TBuffer, TCommands, TTexture> _device;
        private readonly TextureOwner _image;

        protected SwapChainBase(Surface surface, Format format, PresentMode mode, TextureUsage usage)
            : this((GraphicsDevice<TBuffer, TCommands, TTexture>)surface.Device, surface, format, mode, usage) { }

        private SwapChainBase(GraphicsDevice<TBuffer, TCommands, TTexture> device, Surface surface,
            Format format, PresentMode mode, TextureUsage usage)
            : base(surface, format, mode, usage, checked(++device._nextSlot))
        {
            _device = device;
            _image = new(device, default, default, default!, this);
        }

        protected abstract FrameStatus AcquireCore(PixelSize size, out TTexture texture, out PixelSize actual);
        protected abstract void ReleaseCore(FrameDisposition disposition);

        protected internal virtual void BeginRenderCore(TCommands commands) { }
        protected internal virtual void BeforeSubmitCore(TCommands commands) { }

        protected sealed override FrameStatus AcquireImage(PixelSize size, TextureId id, out PixelSize actual)
        {
            var status = AcquireCore(size, out var texture, out actual);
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
                ReleaseCore(FrameDisposition.Discarded);
                throw;
            }
        }

        protected sealed override void ReleaseImage(FrameDisposition disposition)
        {
            _device._textures.Remove(_image.Id.Slot);
            _image.Texture = default!;
            ReleaseCore(disposition);
        }
    }
}
