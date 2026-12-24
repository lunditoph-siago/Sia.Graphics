using Sia.Graphics;

namespace Sia.WebGPU;

public sealed partial class WgpuGraphicsDevice
{
    /// <summary>Select a compatible adapter and open the requested window or canvas.</summary>
    public static async Task<(WgpuGraphicsDevice Device, ISurface Surface)> CreateForSurfaceAsync(
        SurfaceSource source, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        var (device, surface) = await CreateCoreAsync(source, cancellation).ConfigureAwait(OperatingSystem.IsBrowser());
        return (device, surface!);
    }

    /// <summary>Open an additional surface. Browser canvases use an ID selector such as #canvas.</summary>
    public ValueTask<ISurface> CreateSurfaceAsync(SurfaceSource source, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellation.ThrowIfCancellationRequested();
        CheckIdle();
        if (IsLost) throw new DeviceLostException("The WebGPU device was lost.");
#if BROWSER
        if (source is not SurfaceSource.Canvas canvas)
            throw new PlatformNotSupportedException("Browser WebGPU requires an HTML canvas.");
        return CreateCanvasAsync(canvas.Selector, readback: false, cancellation);
#else
        return new(WrapSurface(CreateNativeSurface(_instance, source)));
#endif
    }

    private static WgpuHandle<WGPUSurface> CreateNativeSurface(WgpuHandle<WGPUInstance> instance, SurfaceSource source)
        => source switch {
            SurfaceSource.Win32 win when OperatingSystem.IsWindows()
                => Wgpu.CreateWindowsSurface(instance, win.Instance, win.Window),
            SurfaceSource.Xlib x when OperatingSystem.IsLinux()
                => Wgpu.CreateXlibSurface(instance, x.Display, x.Window),
            SurfaceSource.Wayland wayland when OperatingSystem.IsLinux()
                => Wgpu.CreateWaylandSurface(instance, wayland.Display, wayland.Surface),
            SurfaceSource.MetalLayer metal when OperatingSystem.IsMacOS() || OperatingSystem.IsIOS()
                => Wgpu.CreateMetalLayerSurface(instance, metal.Layer),
            _ => throw new PlatformNotSupportedException("The WebGPU surface does not match the host platform.")
        };

    private WgpuSurface WrapSurface(WgpuHandle<WGPUSurface> surface)
    {
        try {
            return AttachSurface(new WgpuSurface(this, surface));
        }
        catch {
            Wgpu.Release(ref surface);
            throw;
        }
    }

    private sealed class WgpuSurface(WgpuGraphicsDevice device, WgpuHandle<WGPUSurface> handle) : Surface(device)
    {
        public WgpuHandle<WGPUSurface> Handle => handle;
        public bool Lost { get; set; }
#if BROWSER
        public CanvasBinding? Canvas { get; set; }
#endif

        protected override SurfaceCapabilities QueryCapabilitiesCore()
        {
            if (Lost) throw new SurfaceLostException("The WebGPU surface was lost.");
            var graphics = (WgpuGraphicsDevice)Device;
            var caps = Wgpu.GetSurfaceCapabilities(handle, graphics._adapter);
            var formats = new List<Format>();
            foreach (var format in caps.Formats) {
                switch (format) {
                    case WGPUTextureFormat.BGRA8Unorm: formats.Add(Format.Bgra8Unorm); break;
                    case WGPUTextureFormat.RGBA8Unorm: formats.Add(Format.Rgba8Unorm); break;
                    case WGPUTextureFormat.RGBA16Float: formats.Add(Format.Rgba16Float); break;
                }
            }
            var modes = new List<PresentMode>();
            foreach (var mode in caps.PresentModes) {
                switch (mode) {
                    case WGPUPresentMode.Fifo: modes.Add(PresentMode.Fifo); break;
                    case WGPUPresentMode.Immediate: modes.Add(PresentMode.Immediate); break;
                    case WGPUPresentMode.Mailbox: modes.Add(PresentMode.Mailbox); break;
                }
            }
            var usages = TextureUsage.None;
            if (caps.Usages.HasFlag(WGPUTextureUsage.RenderAttachment)) usages |= TextureUsage.Attachment;
            if (caps.Usages.HasFlag(WGPUTextureUsage.TextureBinding)) usages |= TextureUsage.Sampled;
            if (caps.Usages.HasFlag(WGPUTextureUsage.CopySrc)) usages |= TextureUsage.CopySrc;
            if (caps.Usages.HasFlag(WGPUTextureUsage.CopyDst)) usages |= TextureUsage.CopyDst;
            var max = graphics._limits.MaxTextureDimension2D;
            return new(formats.ToArray(), modes.ToArray(), usages, new(1, 1), new(max, max));
        }

        protected override SwapChainBase CreateSwapChainCore(Format format, PresentMode mode, TextureUsage usage)
            => new WgpuSwapChain(this, format, mode, usage);

        protected override void DisposeCore()
        {
            Wgpu.Release(ref handle);
#if BROWSER
            Canvas?.Dispose();
#endif
        }
    }
}
