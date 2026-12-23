#if BROWSER
using System.Runtime.InteropServices.JavaScript;
using Sia.WebGPU;

namespace Sia.Graphics.Example;

internal static partial class Program
{
    public static async Task Main()
    {
        var source = new SurfaceSource.Canvas("#canvas");
        var reactive = IsReactive();
        var ready = false;
        var retries = 0;
        while (true) {
            try {
                var (device, surface) = await WgpuGraphicsDevice.CreateForSurfaceAsync(source);
                await using var graphics = device;
                using var display = surface;
                FrameStatus status;
                do {
                    await using var chain = display.CreateSwapChain();
                    using var scene = new Scene(chain, reactive);
                    do {
                        if (!await NextFrame()) return;
                        status = scene.Draw(new((uint)Width(), (uint)Height()));
                        if (status == FrameStatus.Success) {
                            if (!ready) {
                                Ready();
                                ready = true;
                            }
                            retries = 0;
                        }
                    } while (status is FrameStatus.Success or FrameStatus.Skipped);
                    if (++retries > 3) throw new InvalidOperationException($"Failed to recover from {status}.");
                } while (status == FrameStatus.RecreateSwapChain);
            }
            catch (Exception error) when (error is DeviceLostException or SurfaceLostException && ++retries <= 3) { }
        }
    }

    [JSImport("nextFrame", "main.js")]
    [return: JSMarshalAs<JSType.Promise<JSType.Boolean>>]
    private static partial Task<bool> NextFrame();

    [JSImport("width", "main.js")]
    private static partial int Width();

    [JSImport("height", "main.js")]
    private static partial int Height();

    [JSImport("isReactive", "main.js")]
    private static partial bool IsReactive();

    [JSImport("ready", "main.js")]
    private static partial void Ready();
}
#endif
