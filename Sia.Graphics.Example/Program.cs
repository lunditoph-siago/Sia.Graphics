#if !BROWSER
using Sia.D3D12;
using Sia.GLFW;
using Sia.Vulkan;
using Sia.WebGPU;

namespace Sia.Graphics.Example;

internal static class Program
{
    public static int Main(string[] args)
    {
        if (args is ["--help"] or ["-h"] || args is not ([] or [_] or [_, "--reactive"] or [_, "--output", _])) {
            Console.WriteLine("Sia.Graphics.Example [webgpu|vulkan|d3d12] [--reactive | --output sunset.ppm]");
            return args is ["--help"] or ["-h"] ? 0 : 1;
        }

        var backend = args.Length == 0 ? (OperatingSystem.IsWindows() ? "d3d12" : "vulkan") : args[0].ToLowerInvariant();
        try {
            if (args is [_, "--output", var path])
                SaveImage(path, RenderAsync(backend).GetAwaiter().GetResult());
            else
                Show(backend, args is [_, "--reactive"]);
            return 0;
        }
        catch (Exception error) {
            Console.Error.WriteLine($"{backend}: {error.Message}");
            return 1;
        }
    }

    private static void Show(string backend, bool reactive)
    {
        Glfw.Initialize();
        GlfwWindow window = default;
        try {
            window = Glfw.CreateWindow(new(Scene.Width, Scene.Height, $"Sia.Graphics · Sunset · {backend}"),
                new GlfwWindowOptions(ClientApi.NoApi));
            var retries = 0;
            while (!Glfw.ShouldClose(window)) {
                try {
                    var (device, surface) = Connect(backend, GetSource(window));
                    try {
                        using var display = surface;
                        FrameStatus status;
                        do {
                            status = DrawWindow(window, display, reactive, ref retries);
                        } while (status == FrameStatus.RecreateSwapChain);
                    }
                    finally {
                        device.DisposeAsync().AsTask().GetAwaiter().GetResult();
                    }
                }
                catch (Exception error) when (error is DeviceLostException or SurfaceLostException && ++retries <= 3) { }
            }
        }
        finally {
            Glfw.DestroyWindow(ref window);
            Glfw.Terminate();
        }
    }

    // GLFW dispatch and native presentation stay on the main thread.
    private static FrameStatus DrawWindow(GlfwWindow window, ISurface surface, bool reactive, ref int retries)
    {
        var chain = surface.CreateSwapChain();
        try {
            using var scene = new Scene(chain, reactive);
            while (true) {
                Glfw.PollEvents();
                if (Glfw.ShouldClose(window)) return FrameStatus.Success;
                var size = Glfw.GetFramebufferSize(window);
                if (size.Width <= 0 || size.Height <= 0) {
                    Glfw.WaitEvents();
                    continue;
                }

                var status = scene.Draw(new((uint)size.Width, (uint)size.Height));
                if (status == FrameStatus.Success) retries = 0;
                else if (status == FrameStatus.Skipped) Thread.Sleep(1);
                else {
                    if (++retries > 3) throw new InvalidOperationException($"Failed to recover from {status}.");
                    return status;
                }
            }
        }
        finally {
            chain.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    private static (IGraphicsDevice Device, ISurface Surface) Connect(string backend, SurfaceSource source) => backend switch {
        "webgpu" => WgpuGraphicsDevice.CreateForSurfaceAsync(source).GetAwaiter().GetResult(),
        "vulkan" => VkGraphicsDevice.CreateForSurface(source),
        "d3d12" when OperatingSystem.IsWindows() => Dx12GraphicsDevice.CreateForSurface(source),
        "d3d12" => throw new PlatformNotSupportedException("D3D12 requires Windows."),
        _ => throw new ArgumentException("Choose webgpu, vulkan or d3d12.")
    };

    private static SurfaceSource GetSource(GlfwWindow window)
    {
        if (OperatingSystem.IsWindows())
            return new SurfaceSource.Win32(GlfwPlatformNative.GetCurrentWin32ModuleHandle(), Glfw.GetWin32Window(window));
        if (OperatingSystem.IsLinux()) {
            var display = Glfw.GetWaylandDisplay();
            return display != 0
                ? new SurfaceSource.Wayland(display, Glfw.GetWaylandWindow(window))
                : new SurfaceSource.Xlib(Glfw.GetX11Display(), (ulong)Glfw.GetX11Window(window));
        }
        throw new PlatformNotSupportedException("This example supports Win32, X11 and Wayland windows.");
    }

    private static async Task<uint[]> RenderAsync(string backend)
    {
        await using IGraphicsDevice device = backend switch {
            "webgpu" => await WgpuGraphicsDevice.CreateAsync(),
            "vulkan" => VkGraphicsDevice.Create(),
            "d3d12" when OperatingSystem.IsWindows() => Dx12GraphicsDevice.Create(),
            "d3d12" => throw new PlatformNotSupportedException("D3D12 requires Windows."),
            _ => throw new ArgumentException("Choose webgpu, vulkan or d3d12.")
        };
        return await Scene.RenderAsync(device);
    }

    private static void SaveImage(string path, uint[] pixels)
    {
        using var output = new BinaryWriter(File.Create(path));
        output.Write($"P6\n{Scene.Width} {Scene.Height}\n255\n".ToCharArray());
        foreach (var pixel in pixels) {
            output.Write((byte)pixel);
            output.Write((byte)(pixel >> 8));
            output.Write((byte)(pixel >> 16));
        }
        Console.WriteLine(Path.GetFullPath(path));
    }
}
#endif
