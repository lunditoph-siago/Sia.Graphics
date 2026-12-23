#if !BROWSER
using Sia.D3D12;
using Sia.Vulkan;
using Sia.WebGPU;

namespace Sia.Graphics.Example;

internal static class Program
{
    public static int Main(string[] args)
    {
        if (args is ["--help"] or ["-h"] || args is not ([] or [_] or [_, "--output", _])) {
            Console.WriteLine("Sia.Graphics.Example [webgpu|vulkan|d3d12] [--output sunset.ppm]");
            return args is ["--help"] or ["-h"] ? 0 : 1;
        }

        var backend = args.Length == 0 ? (OperatingSystem.IsWindows() ? "d3d12" : "vulkan") : args[0].ToLowerInvariant();
        try {
            // GLFW creates and services the window on the main thread.
            var pixels = RenderAsync(backend).GetAwaiter().GetResult();
            if (args is [_, "--output", var path])
                SaveImage(path, pixels);
            else
                Preview.Show(backend, pixels);
            return 0;
        }
        catch (Exception error) {
            Console.Error.WriteLine($"{backend}: {error.Message}");
            return 1;
        }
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
