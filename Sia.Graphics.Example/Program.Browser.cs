#if BROWSER
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;
using Sia.WebGPU;

namespace Sia.Graphics.Example;

internal static partial class Program
{
    // The managed entry thread owns both the scene and its animation callback.
    private static Action? s_DrawFrame;

    public static async Task Main()
    {
        var source = new SurfaceSource.Canvas("#canvas");
        var reactive = IsReactive();
        var ready = false;
        var retries = 0;

        while (true) {
            try {
                await using var graphics = await WgpuGraphicsDevice.CreateAsync();
                do {
                    if (IsClosing()) return;
                    var status = await RenderSurfaceAsync(graphics);
                    if (status == null) return;
                    if (status == FrameStatus.DeviceLost) break;
                } while (!graphics.IsLost);
            }
            catch (DeviceLostException) {
                if (++retries > 3) throw;
            }
            if (IsClosing()) return;
        }

        async Task<FrameStatus?> RenderSurfaceAsync(WgpuGraphicsDevice graphics)
        {
            try {
                using var display = await graphics.CreateSurfaceAsync(source);
                while (true) {
                    await using var chain = display.CreateSwapChain();
                    using var scene = new Scene(chain, reactive);
                    var status = await RenderAsync(scene);
                    if (status == null || IsClosing()) return null;
                    if (++retries > 3) throw new InvalidOperationException($"Failed to recover from {status}.");
                    if (status != FrameStatus.RecreateSwapChain) return status;
                }
            }
            catch (SurfaceLostException) {
                if (IsClosing()) return null;
                if (++retries > 3) throw;
                return FrameStatus.SurfaceLost;
            }
        }

        async Task<FrameStatus?> RenderAsync(Scene scene)
        {
            var size = default(PixelSize);
            var change = NextSize();
            FrameStatus? result = null;
            ExceptionDispatchInfo? failure = null;
            int? frame = null;
            s_DrawFrame = Draw;
            try {
                while (true) {
                    var pixels = await change;
                    failure?.Throw();
                    if (result != null || DecodeSize(pixels) is not { } next) return result;
                    size = next;
                    change = NextSize();
                    if (!size.IsEmpty && !change.IsCompleted) frame ??= Schedule();
                }
            }
            finally {
                s_DrawFrame = null;
                if (frame is { } id) CancelFrame(id);
            }

            void Draw()
            {
                frame = null;
                if (size.IsEmpty || change.IsCompleted) return;
                try {
                    frame = Schedule();
                    var status = scene.Draw(size);
                    if (status == FrameStatus.Skipped) return;
                    if (status == FrameStatus.Success) {
                        if (!ready) {
                            Ready();
                            ready = true;
                        }
                        retries = 0;
                        return;
                    }
                    result = status;
                }
                catch (Exception error) { failure = ExceptionDispatchInfo.Capture(error); }

                // Wake the current wait before a replacement scene starts sampling.
                s_DrawFrame = null;
                StopSampling();
            }
        }
    }

    // A single value avoids synchronous property reads from the page during a resize.
    private static PixelSize? DecodeSize(long pixels)
        => pixels == -1 ? null : new((uint)(pixels >> 32), unchecked((uint)pixels));

    private static unsafe int Schedule() => RequestFrame(&OnFrame, 0);

    [UnmanagedCallersOnly]
    private static int OnFrame(double timestamp, nint state)
    {
        s_DrawFrame?.Invoke();
        return 0;
    }

    [DllImport("__Internal_emscripten", EntryPoint = "emscripten_request_animation_frame")]
    private static extern unsafe int RequestFrame(delegate* unmanaged<double, nint, int> callback, nint state);

    [DllImport("__Internal_emscripten", EntryPoint = "emscripten_cancel_animation_frame")]
    private static extern void CancelFrame(int id);

    [JSImport("nextSize", "main.js")]
    [return: JSMarshalAs<JSType.Promise<JSType.BigInt>>]
    private static partial Task<long> NextSize();

    [JSImport("stopSampling", "main.js")]
    private static partial void StopSampling();

    [JSImport("isClosing", "main.js")]
    private static partial bool IsClosing();

    [JSImport("isReactive", "main.js")]
    private static partial bool IsReactive();

    [JSImport("ready", "main.js")]
    private static partial void Ready();
}
#endif
