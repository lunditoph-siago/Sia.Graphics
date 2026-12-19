using System.Runtime.InteropServices.JavaScript;
using Sia.Graphics;
using Sia.Window;

namespace Sia.WebGPU.Example;

#if BROWSER
internal sealed partial class CornellBoxApp
{
    private double? _previousAnimationFrameTime;

    public async Task RunAsync()
    {
        await InitializeAsync();

        Console.WriteLine("Cornell Box path tracer controls:");
        Console.WriteLine("  arrows orbit | W/S dolly | -/= exposure | [/] samples");
        Console.WriteLine("  ,/. bounces | O/P aperture | M shader | R reset | Esc close");

        try {
            await RunCanvasLoopAsync();
        }
        finally {
            await Task.WhenAll(_frames);
        }
    }

    private bool RenderAnimationFrame(double timestampMilliseconds)
    {
        if (ShouldClose()) {
            return false;
        }

        PollEvents();

        var currentTime = timestampMilliseconds / 1000.0;
        var deltaTime = _previousAnimationFrameTime is double previousTime
            ? (float)System.Math.Min(currentTime - previousTime, 0.1)
            : 0f;
        _previousAnimationFrameTime = currentTime;

        HandleInput(deltaTime);
        UpdateUi();
        Wgpu.ProcessEvents(_instance);
        if (ResizeIfNeeded() && RenderFrame()) UpdateWindowTitle(currentTime);

        return !ShouldClose();
    }

    private async Task InitializeAsync()
    {
        _browserCanvas = CreateBrowserCanvas();
        var images = LoadShaderInputs();
        var initialFrame = await NextCanvasFrame(_browserCanvas);
        await Task.Yield();
        var dimensions = ParseCanvasFrame(initialFrame);
        var initialSize = new WindowSize((int)dimensions[1], (int)dimensions[2]);
        InitializeWindow(
            new WindowDescriptor(
                initialSize.Width,
                initialSize.Height,
                "Sia.WebGPU · Cornell Box Path Tracer",
                Resizable: true));

        _instance = Wgpu.CreateInstance();

        _adapter = await AwaitBrowserGpuAsync(RequestBrowserAdapterAsync());

        _device = await AwaitBrowserGpuAsync(Wgpu.RequestDeviceAsync(_adapter));
        _queue = Wgpu.GetQueue(_device);
        _maxCanvasDimension = checked((int)Wgpu.GetLimits(_device).MaxTextureDimension2D);
        _target = await WgpuRenderTarget.FromCanvasAsync(_instance, _device, _queue, "canvas",
            GetCanvasPresentation() == "normal" ? WgpuCanvasPresentation.Readback : WgpuCanvasPresentation.Direct);
        _surfaceFormat = _target.Format;
        using var inputs = await images;
        InitializeShaders(
            inputs.GetPropertyAsByteArray("assembly") ?? throw new InvalidDataException("Missing shader assembly."),
            inputs.GetPropertyAsByteArray("intrinsics") ?? throw new InvalidDataException("Missing shader intrinsics."),
            ReadShaderBackend());
        ApplyCanvasFrame(dimensions);
        CreateUniformBuffer();
        CreatePipelineLayout();
        InitializeUi();
        InitializeRenderGraph();
        ResizeIfNeeded(force: true);
    }

    private async Task<T> AwaitBrowserGpuAsync<T>(Task<T> request)
    {
        do {
            await NextCanvasFrame(_browserCanvas!);
            await Task.Yield();
        } while (!request.IsCompleted);
        return await request;
    }

    [JSImport("loadShaderInputs", "main.js")]
    private static partial Task<JSObject> LoadShaderInputs();

    [JSImport("shaderFormat", "main.js")]
    private static partial string GetShaderFormat();

    [JSImport("setShaderFormat", "main.js")]
    private static partial void SetShaderFormat(string format);

    private static ShaderBackend ReadShaderBackend() => GetShaderFormat() switch {
        "wgsl" => ShaderBackend.Wgsl,
        "spirv" => ShaderBackend.Spirv,
        _ => ShaderBackend.CSharp,
    };

    private async Task<WgpuHandle<WGPUAdapter>> RequestBrowserAdapterAsync()
    {
        try {
            return await Wgpu.RequestAdapterAsync(_instance, BuildAdapterOptions());
        }
        catch (WgpuException coreError) {
            try {
                return await Wgpu.RequestAdapterAsync(
                    _instance,
                    BuildAdapterOptions(
                        WGPUFeatureLevel.Compatibility,
                        WGPUPowerPreference.Undefined));
            }
            catch (WgpuException compatibilityError) {
                throw new WgpuException(
                    $"Browser adapter requests failed. Core: {coreError.Message} " +
                    $"Compatibility: {compatibilityError.Message}");
            }
        }
    }
}
#endif
