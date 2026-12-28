using Sia.Graphics;

namespace Sia.WebGPU;

public sealed partial class WgpuGraphicsDevice
{
    private sealed class WgpuSwapChain(WgpuSurface surface, Format format, PresentMode mode, TextureUsage usage)
        : SwapChainBase(surface, format, mode, usage)
    {
        private readonly WgpuSurface _surface = surface;
        private readonly Task?[] _frames = new Task?[3];
        private int _nextFrame;
        private WgpuHandle<WGPUTexture> _image;
        private PixelSize _configured;
        private bool _refresh;

        protected override FrameStatus AcquireCore(PixelSize size, out WgpuHandle<WGPUTexture> texture, out PixelSize actual)
        {
            texture = default;
            var graphics = (WgpuGraphicsDevice)Device;
            var max = graphics._limits.MaxTextureDimension2D;
            actual = new(System.Math.Min(size.Width, max), System.Math.Min(size.Height, max));
            if (_surface.Lost) return FrameStatus.SurfaceLost;
            try {
#if BROWSER
                _surface.Canvas?.CheckError();
#endif
                // Leave the surface free for a newer camera sample while the
                // oldest frame is pending. Never block a browser animation callback.
                if (_frames[_nextFrame] is { IsCompleted: false } oldest) {
                    graphics.PollCore();
                    if (graphics.IsLost) return FrameStatus.DeviceLost;
                    if (!oldest.IsCompleted) return FrameStatus.Skipped;
                }
                if (_refresh || _configured != actual) Configure(graphics, actual);
                var acquired = Wgpu.AcquireSurfaceTexture(_surface.Handle);
                var status = acquired.Status;
                if (acquired.HasTexture && status is WGPUSurfaceGetCurrentTextureStatus.SuccessOptimal
                    or WGPUSurfaceGetCurrentTextureStatus.SuccessSuboptimal) {
                    _refresh = status == WGPUSurfaceGetCurrentTextureStatus.SuccessSuboptimal;
                    texture = _image = acquired.Texture;
                    return FrameStatus.Success;
                }

                Wgpu.Release(ref acquired);
                if (status == WGPUSurfaceGetCurrentTextureStatus.Timeout) return FrameStatus.Skipped;
                _refresh = true;
                if (status == WGPUSurfaceGetCurrentTextureStatus.Outdated) return FrameStatus.RecreateSwapChain;
                if (status == WGPUSurfaceGetCurrentTextureStatus.Lost) {
                    _surface.Lost = true;
                    return FrameStatus.SurfaceLost;
                }
                throw new WgpuException($"Surface acquisition failed: {status}.");
            }
            catch (WgpuException) when (Device.IsLost) {
                return FrameStatus.DeviceLost;
            }
        }

        private unsafe void Configure(WgpuGraphicsDevice graphics, PixelSize size)
        {
            Wgpu.ConfigureSurface(_surface.Handle, new WGPUSurfaceConfiguration {
                Device = graphics._device.Pointer,
                Format = ToNative(Format),
                Usage = ToNative(Usage),
                Width = size.Width,
                Height = size.Height,
                AlphaMode = WGPUCompositeAlphaMode.Auto,
                PresentMode = PresentMode switch {
                    PresentMode.Fifo => WGPUPresentMode.Fifo,
                    PresentMode.Mailbox => WGPUPresentMode.Mailbox,
                    PresentMode.Immediate => WGPUPresentMode.Immediate,
                    _ => throw new ArgumentOutOfRangeException(nameof(PresentMode))
                }
            });
            _configured = size;
            _refresh = false;
        }

        protected override FrameStatus PresentCore()
        {
            if (Wgpu.PresentSurface(_surface.Handle) == WGPUStatus.Success) {
                _frames[_nextFrame] = ((WgpuGraphicsDevice)Device)._lastSubmission;
                _nextFrame = (_nextFrame + 1) % _frames.Length;
                return FrameStatus.Success;
            }
            if (Device.IsLost) return FrameStatus.DeviceLost;
            throw new WgpuException("WebGPU surface presentation failed.");
        }

        protected override void ReleaseCore(FrameDisposition disposition)
        {
            Wgpu.Release(ref _image);
            // Discard the acquired image before it can be handed out on another frame.
            if (disposition != FrameDisposition.Presented) Unconfigure();
        }

        private void Unconfigure()
        {
            if (_configured.IsEmpty) return;
            Wgpu.UnconfigureSurface(_surface.Handle);
            _configured = default;
        }

        protected override ValueTask DisposeCoreAsync()
        {
            Unconfigure();
            if (!OperatingSystem.IsWindows() || Device.IsLost) return ValueTask.CompletedTask;
            // Dawn defers DXGI releases past the last render ticket. Advance
            // the queue before another surface can reuse the same HWND.
            var graphics = (WgpuGraphicsDevice)Device;
            Wgpu.Submit(graphics._queue, []);
            return new(graphics.WaitCoreAsync(graphics.CompletionCore(), default));
        }
    }
}
