#if BROWSER
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;
using Sia.WebGPU;

namespace Sia.Graphics.Example;

internal static partial class Program
{
    public static async Task Main()
    {
        await using var device = await WgpuGraphicsDevice.CreateAsync();
        var pixels = await Scene.RenderAsync(device);
        Present(MemoryMarshal.AsBytes(pixels.AsSpan()), Scene.Width, Scene.Height);
    }

    [JSImport("present", "main.js")]
    private static partial void Present([JSMarshalAs<JSType.MemoryView>] Span<byte> rgba, int width, int height);
}
#endif
