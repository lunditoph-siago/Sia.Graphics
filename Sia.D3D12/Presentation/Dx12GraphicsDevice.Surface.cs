using System.Runtime.InteropServices;
using Sia.Graphics;

namespace Sia.D3D12;

public sealed partial class Dx12GraphicsDevice
{
    private const uint k_MaxSurfaceSize = 16384;

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int IsWindow(nint window);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int IsIconic(nint window);

    public static (Dx12GraphicsDevice Device, ISurface Surface) CreateForSurface(SurfaceSource source)
    {
        var window = GetWindow(source);
        var device = Create();
        try {
            return (device, AttachSurface(new Dx12Surface(device, window)));
        }
        catch {
            device.DisposeAsync().AsTask().GetAwaiter().GetResult();
            throw;
        }
    }

    public ISurface CreateSurface(SurfaceSource source)
        => AttachSurface(new Dx12Surface(this, GetWindow(source)));

    private static nint GetWindow(SurfaceSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!OperatingSystem.IsWindows() || source is not SurfaceSource.Win32 win32)
            throw new PlatformNotSupportedException("D3D12 presentation requires a Win32 window.");
        if (win32.Window == 0) throw new ArgumentException("Expected a nonzero HWND.", nameof(source));
        RequireWindow(win32.Window);
        return win32.Window;
    }

    private static void RequireWindow(nint window)
    {
        if (IsWindow(window) == 0) throw new SurfaceLostException("The D3D12 window was destroyed.");
    }

    private sealed class Dx12Surface(Dx12GraphicsDevice device, nint window) : Surface(device)
    {
        protected override SurfaceCapabilities QueryCapabilitiesCore()
        {
            RequireWindow(window);
            return new(new[] { Format.Bgra8Unorm, Format.Rgba8Unorm, Format.Rgba16Float },
                new[] { PresentMode.Fifo, PresentMode.Immediate }, TextureUsage.Attachment,
                new(1, 1), new(k_MaxSurfaceSize, k_MaxSurfaceSize));
        }

        protected override SwapChainBase CreateSwapChainCore(Format format, PresentMode mode, TextureUsage usage)
            => new Dx12SwapChain(this, window, format, mode, usage);

        // The window belongs to the host. DXGI owns resources only while a chain exists.
        protected override void DisposeCore() { }
    }
}
