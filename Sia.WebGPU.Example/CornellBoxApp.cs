using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
#if !BROWSER
using Sia.GLFW;
#endif
using Sia.Graphics;
using Sia.Graphics.Compute;
using Sia.Graphics.Reactive;
using Sia.Input;
using Sia.Shader.Compiler;
using Sia.Shader.Compiler.Spirv;
using Sia.Shader.Compiler.Wgsl;
using Sia.Window;

namespace Sia.WebGPU.Example;

internal sealed unsafe partial class CornellBoxApp : IDisposable
{
    private const int k_InitialWidth = 1280;
    private const int k_InitialHeight = 720;
    private const int k_UniformSize = 64;
    private const int k_InFlight = 2;
    private enum ShaderBackend
    {
        Wgsl,
        CSharp,
        Spirv,
    }

    private sealed record SpirvAssets(byte[] Vertex, byte[] Compute, byte[] Fragment);
    private sealed record CachedBackend(
        CompiledComputeShader Compute,
        string? VertexWgsl,
        string? FragmentWgsl,
        double CompileMs);

    private readonly Queue<Task> _frames = new(k_InFlight);
    private readonly byte[][] _parameters = Enumerable.Range(0, k_InFlight)
        .Select(static _ => new byte[k_UniformSize]).ToArray();
    private readonly Dictionary<ShaderBackend, CachedBackend> _cachedBackends = [];
    private int _parameterIndex;
    private ShaderBackend _shaderBackend;
    private double _shaderCompileMs;
    private SpirvAssets? _spirvAssets;
#if !BROWSER
    private byte[]? _assemblyImage;
    private byte[]? _intrinsicImage;
#endif
    private CompiledComputeShader _pathShader = null!;
    private ComputeProgram? _pathProgram;
    private int _pathDispatch;
    private ulong _accumulationSize;
    private ulong _maxPixels;
    private WgpuHandle<WGPUBuffer> _accumulation;
    private WgpuHandle<WGPUBindGroup> _presentationGroup;
    private readonly HashSet<Key> _downKeys = [];
    private readonly HashSet<Key> _pressedKeys = [];

#if !BROWSER
    private GlfwWindow _window;
#endif
    private WgpuHandle<WGPUInstance> _instance;
    private WgpuHandle<WGPUSurface> _surface;
    private WgpuHandle<WGPUAdapter> _adapter;
    private WgpuHandle<WGPUDevice> _device;
    private WgpuHandle<WGPUQueue> _queue;
    private WgpuHandle<WGPUBuffer> _uniformBuffer;
    private WgpuHandle<WGPUBindGroupLayout> _bindGroupLayout;
    private WgpuHandle<WGPUPipelineLayout> _pipelineLayout;
    private WgpuHandle<WGPURenderPipeline> _presentationPipeline;
    private WGPUTextureFormat _surfaceFormat;
    private int _framebufferWidth;
    private int _framebufferHeight;
    private uint _frameIndex;
    private WgpuRenderTarget? _target;
    private bool _disposed;

    private float _cameraYaw;
    private float _cameraPitch = -0.035f;
    private float _cameraDistance = 3.35f;
    private float _exposure = 1.15f;
    private float _aperture = 0.012f;
    private float _focusDistance = 3.35f;
    private int _samplesPerFrame = 2;
    private int _maxBounces = 7;
    private double _lastTitleUpdate;

#if !BROWSER
    public void Run()
    {
        Initialize();

        Console.WriteLine("Cornell Box path tracer controls:");
        Console.WriteLine("  arrows orbit | W/S dolly | -/= exposure | [/] samples");
        Console.WriteLine("  ,/. bounces | O/P aperture | M shader | R reset | Esc close");

        var clock = Stopwatch.StartNew();
        var previousTime = clock.Elapsed.TotalSeconds;

        while (!ShouldClose()) {
            PollEvents();

            var currentTime = clock.Elapsed.TotalSeconds;
            var deltaTime = (float)System.Math.Min(currentTime - previousTime, 0.1);
            previousTime = currentTime;

            HandleInput(deltaTime);
            UpdateUi();
            Wgpu.ProcessEvents(_instance);
            if (!ResizeIfNeeded()) {
                Thread.Sleep(16);
                continue;
            }

            if (!RenderFrame()) Thread.Sleep(1);
            UpdateWindowTitle(currentTime);
        }
    }

    private void Initialize()
    {
        InitializeWindow(
            new WindowDescriptor(
                k_InitialWidth,
                k_InitialHeight,
                "Sia.WebGPU · Cornell Box Path Tracer",
                Resizable: true));

        _instance = Wgpu.CreateInstance();
        _surface = CreateSurface(_instance, _window);

        var adapterOptions = BuildAdapterOptions();
        _adapter = Wgpu.RequestAdapter(_instance, in adapterOptions);

        var surfaceInfo = GetSurfaceInfo(_surface, _adapter);
        _surfaceFormat = surfaceInfo.Format;

        _device = Wgpu.RequestDevice(_adapter);
        _queue = Wgpu.GetQueue(_device);
        _target = WgpuRenderTarget.FromSurface(
            _device, _queue, _surface, _surfaceFormat, surfaceInfo.AlphaMode, surfaceInfo.PresentMode);

        CreateUniformBuffer();
        CreatePipelines(ShaderBackend.CSharp);
        InitializeUi();
        InitializeRenderGraph();
        ResizeIfNeeded(force: true);
    }

#endif

    private WGPURequestAdapterOptions BuildAdapterOptions(
        WGPUFeatureLevel featureLevel = WGPUFeatureLevel.Core,
        WGPUPowerPreference powerPreference = WGPUPowerPreference.HighPerformance) => new() {
            NextInChain = null,
            FeatureLevel = featureLevel,
            PowerPreference = powerPreference,
            ForceFallbackAdapter = 0,
            BackendType = WGPUBackendType.Undefined,
            CompatibleSurface = Pointer(_surface),
        };

#if !BROWSER
    private static WgpuHandle<WGPUSurface> CreateSurface(
        WgpuHandle<WGPUInstance> instance,
        GlfwWindow window)
    {
        if (OperatingSystem.IsWindows()) {
            return Wgpu.CreateWindowsSurface(
                instance,
                GlfwPlatformNative.GetCurrentWin32ModuleHandle(),
                Glfw.GetWin32Window(window),
                "Cornell Box surface");
        }

        if (OperatingSystem.IsLinux()) {
            var waylandDisplay = Glfw.GetWaylandDisplay();
            if (waylandDisplay != 0) {
                return Wgpu.CreateWaylandSurface(
                    instance,
                    waylandDisplay,
                    Glfw.GetWaylandWindow(window),
                    "Cornell Box surface");
            }

            return Wgpu.CreateXlibSurface(
                instance,
                Glfw.GetX11Display(),
                (ulong)Glfw.GetX11Window(window),
                "Cornell Box surface");
        }

        throw new PlatformNotSupportedException(
            "This example currently creates WebGPU surfaces for Win32, X11, and Wayland.");
    }

    private static SurfaceInfo GetSurfaceInfo(
        WgpuHandle<WGPUSurface> surface,
        WgpuHandle<WGPUAdapter> adapter)
    {
        var capabilities = default(WGPUSurfaceCapabilities);
        var status = WgpuUnsafe.wgpuSurfaceGetCapabilities(
            Pointer(surface),
            Pointer(adapter),
            &capabilities);
        if (status != WGPUStatus.Success) {
            throw new WgpuException($"Surface capability query failed with status {status}.");
        }

        try {
            if ((capabilities.Usages & WGPUTextureUsage.RenderAttachment) == 0) {
                throw new WgpuException("The selected surface cannot be used as a render attachment.");
            }
            if (capabilities.FormatCount == 0) {
                throw new WgpuException("The selected surface exposes no texture formats.");
            }

            var format = PickSurfaceFormat(in capabilities);
            var alphaMode = PickAlphaMode(in capabilities);
            var presentMode = PickPresentMode(in capabilities);
            return new SurfaceInfo(format, alphaMode, presentMode);
        }
        finally {
            WgpuUnsafe.wgpuSurfaceCapabilitiesFreeMembers(capabilities);
        }
    }

    private static WGPUTextureFormat PickSurfaceFormat(in WGPUSurfaceCapabilities capabilities)
    {
        WGPUTextureFormat[] preferredFormats = [
            WGPUTextureFormat.BGRA8Unorm,
            WGPUTextureFormat.RGBA8Unorm,
            WGPUTextureFormat.BGRA8UnormSrgb,
            WGPUTextureFormat.RGBA8UnormSrgb,
        ];

        foreach (var preferred in preferredFormats) {
            for (nuint index = 0; index < capabilities.FormatCount; index++) {
                if (capabilities.Formats[index] == preferred) {
                    return preferred;
                }
            }
        }

        return capabilities.Formats[0];
    }

    private static WGPUCompositeAlphaMode PickAlphaMode(in WGPUSurfaceCapabilities capabilities)
    {
        for (nuint index = 0; index < capabilities.AlphaModeCount; index++) {
            if (capabilities.AlphaModes[index] == WGPUCompositeAlphaMode.Opaque) {
                return WGPUCompositeAlphaMode.Opaque;
            }
        }

        return capabilities.AlphaModeCount == 0
            ? WGPUCompositeAlphaMode.Auto
            : capabilities.AlphaModes[0];
    }

    private static WGPUPresentMode PickPresentMode(in WGPUSurfaceCapabilities capabilities)
    {
        for (nuint index = 0; index < capabilities.PresentModeCount; index++) {
            if (capabilities.PresentModes[index] == WGPUPresentMode.Fifo) {
                return WGPUPresentMode.Fifo;
            }
        }

        return capabilities.PresentModeCount == 0
            ? WGPUPresentMode.Fifo
            : capabilities.PresentModes[0];
    }

#endif

    private void CreateUniformBuffer()
    {
        var limits = Wgpu.GetLimits(_device);
        _maxPixels = System.Math.Min(limits.MaxStorageBufferBindingSize, limits.MaxBufferSize) / 16;
        if (_maxPixels == 0) throw new NotSupportedException("The adapter does not support storage buffers.");
        var descriptor = new WGPUBufferDescriptor {
            NextInChain = null,
            Label = default,
            Usage = WGPUBufferUsage.Uniform | WGPUBufferUsage.CopyDst,
            Size = k_UniformSize,
            MappedAtCreation = 0,
        };
        _uniformBuffer = Wgpu.CreateBuffer(_device, in descriptor);
    }

    private void CreatePipelines(ShaderBackend backend)
    {
        var entries = stackalloc WGPUBindGroupLayoutEntry[2];
        entries[0] = new WGPUBindGroupLayoutEntry {
            Binding = 0,
            Visibility = WGPUShaderStage.Fragment,
            Buffer = new WGPUBufferBindingLayout {
                Type = WGPUBufferBindingType.ReadOnlyStorage,
                MinBindingSize = 16,
            },
        };
        entries[1] = new WGPUBindGroupLayoutEntry {
            Binding = 1,
            Visibility = WGPUShaderStage.Fragment,
            Buffer = new WGPUBufferBindingLayout {
                Type = WGPUBufferBindingType.Uniform,
                MinBindingSize = k_UniformSize,
            },
        };

        var bindGroupLayoutDescriptor = new WGPUBindGroupLayoutDescriptor {
            NextInChain = null,
            Label = default,
            EntryCount = 2,
            Entries = entries,
        };
        _bindGroupLayout = Wgpu.CreateBindGroupLayout(_device, in bindGroupLayoutDescriptor);

        var layouts = stackalloc WGPUBindGroupLayout*[1];
        layouts[0] = Pointer(_bindGroupLayout);
        var pipelineLayoutDescriptor = new WGPUPipelineLayoutDescriptor {
            NextInChain = null,
            Label = default,
            BindGroupLayoutCount = 1,
            BindGroupLayouts = layouts,
            ImmediateSize = 0,
        };
        _pipelineLayout = Wgpu.CreatePipelineLayout(_device, in pipelineLayoutDescriptor);
        ApplyShaderBackend(backend);
    }

    private void ApplyShaderBackend(ShaderBackend backend)
    {
        var (pathShader, presentationPipeline, compileMs) = BuildShaderPipelines(backend);

        if (_pathProgram is { } program) {
            program.DisposeAsync().GetAwaiter().GetResult();
            _pathProgram = null;
        }
        Wgpu.Release(ref _presentationPipeline);

        _pathShader = pathShader;
        _presentationPipeline = presentationPipeline;
        _shaderBackend = backend;
        _shaderCompileMs = compileMs;
    }

    private (CompiledComputeShader Compute, WgpuHandle<WGPURenderPipeline> Presentation, double CompileMs)
        BuildShaderPipelines(ShaderBackend backend)
    {
        var cached = GetOrCompileBackend(backend);
        WgpuHandle<WGPUShaderModule> vertex = default, present = default;
        try {
            switch (backend) {
#if !BROWSER
                case ShaderBackend.CSharp:
                    vertex = Wgpu.CreateWgslShaderModule(_device, cached.VertexWgsl!, "C# IL fullscreen vertex");
                    present = Wgpu.CreateWgslShaderModule(_device, cached.FragmentWgsl!, "C# IL present fragment");
                    return (cached.Compute, CreateRenderPipeline(
                        vertex, "FullscreenVertex", present, "PresentFragment", _surfaceFormat), cached.CompileMs);
#endif
                case ShaderBackend.Spirv: {
                    var assets = GetSpirvAssets();
                    vertex = Wgpu.CreateSpirvShaderModule(_device, assets.Vertex, "C# fullscreen vertex");
                    present = Wgpu.CreateSpirvShaderModule(_device, assets.Fragment, "C# present fragment");
                    return (cached.Compute, CreateRenderPipeline(
                        vertex, "FullscreenVertex", present, "PresentFragment", _surfaceFormat), cached.CompileMs);
                }
                default:
                    vertex = Wgpu.CreateWgslShaderModule(_device, CornellBoxShaders.Source, "Cornell Box presentation");
                    return (cached.Compute, CreateRenderPipeline(
                        vertex, "vs_main", vertex, "PresentFragment", _surfaceFormat), cached.CompileMs);
            }
        }
        finally {
            Wgpu.Release(ref present);
            Wgpu.Release(ref vertex);
        }
    }

    private CachedBackend GetOrCompileBackend(ShaderBackend backend)
    {
        if (_cachedBackends.TryGetValue(backend, out var existing)) {
            return existing;
        }

        CachedBackend compiled;
        switch (backend) {
#if !BROWSER
            case ShaderBackend.CSharp: {
                var assemblyImage = _assemblyImage ??= File.ReadAllBytes(typeof(CornellBoxApp).Assembly.Location);
                var intrinsicImage = _intrinsicImage ??= File.ReadAllBytes(typeof(Sia.Shader.Gpu).Assembly.Location);
                var startedAt = Stopwatch.GetTimestamp();
                var compiler = new ShaderCompiler();
                var compute = CompiledComputeShader.Compile(new ShaderCompilationRequest(
                    assemblyImage,
                    GetMethodToken(typeof(CornellBoxPathTracerShaders), nameof(CornellBoxPathTracerShaders.PathCompute)),
                    intrinsicImage));
                _ = compute.Wgsl;
                var vertexWgsl = compiler.CompileWgsl(new ShaderCompilationRequest(
                    assemblyImage,
                    GetMethodToken(typeof(CornellBoxRasterShaders), nameof(CornellBoxRasterShaders.FullscreenVertex)),
                    intrinsicImage));
                var fragmentWgsl = compiler.CompileWgsl(new ShaderCompilationRequest(
                    assemblyImage,
                    GetMethodToken(typeof(CornellBoxPathTracerShaders), nameof(CornellBoxPathTracerShaders.PresentFragment)),
                    intrinsicImage));
                var compileMs = System.Math.Round(Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds, 1);
                compiled = new CachedBackend(compute, vertexWgsl, fragmentWgsl, compileMs);
                break;
            }
#endif
            case ShaderBackend.Spirv: {
                var assets = GetSpirvAssets();
                var startedAt = Stopwatch.GetTimestamp();
                var compute = CompiledComputeShader.FromModule(
                    SpirvReader.Parse(assets.Compute), ShaderTarget.Default);
                _ = compute.Wgsl;
                var compileMs = System.Math.Round(Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds, 1);
                compiled = new CachedBackend(compute, null, null, compileMs);
                break;
            }
            default: {
                var startedAt = Stopwatch.GetTimestamp();
                var compute = CompiledComputeShader.FromModule(
                    WgslReader.Parse(CornellBoxShaders.Compute), ShaderTarget.Default);
                _ = compute.Wgsl;
                var compileMs = System.Math.Round(Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds, 1);
                compiled = new CachedBackend(compute, null, null, compileMs);
                break;
            }
        }

        _cachedBackends[backend] = compiled;
        return compiled;
    }

    private SpirvAssets GetSpirvAssets()
    {
        if (_spirvAssets is not null) {
            return _spirvAssets;
        }
#if !BROWSER
        var directory = Path.Combine(AppContext.BaseDirectory, "spirv");
        _spirvAssets = new SpirvAssets(
            File.ReadAllBytes(Path.Combine(directory, "Sia.WebGPU.Example.CornellBoxRasterShaders.FullscreenVertex.spv")),
            File.ReadAllBytes(Path.Combine(directory, "Sia.WebGPU.Example.CornellBoxPathTracerShaders.PathCompute.spv")),
            File.ReadAllBytes(Path.Combine(directory, "Sia.WebGPU.Example.CornellBoxPathTracerShaders.PresentFragment.spv")));
        return _spirvAssets;
#else
        throw new InvalidOperationException("SPIR-V shader assets were not preloaded.");
#endif
    }

#if !BROWSER
    private static int GetMethodToken(Type declaringType, string methodName) =>
        (declaringType.GetMethod(methodName)
            ?? throw new MissingMethodException(declaringType.FullName, methodName)).MetadataToken;

    private bool CanUseSpirvBackend()
    {
        if (_spirvAssets is not null) {
            return true;
        }
        var directory = Path.Combine(AppContext.BaseDirectory, "spirv");
        return File.Exists(Path.Combine(directory, "Sia.WebGPU.Example.CornellBoxRasterShaders.FullscreenVertex.spv"))
            && File.Exists(Path.Combine(directory, "Sia.WebGPU.Example.CornellBoxPathTracerShaders.PathCompute.spv"))
            && File.Exists(Path.Combine(directory, "Sia.WebGPU.Example.CornellBoxPathTracerShaders.PresentFragment.spv"));
    }

    private void CycleShaderBackend()
    {
        var next = _shaderBackend switch {
            ShaderBackend.CSharp => CanUseSpirvBackend() ? ShaderBackend.Spirv : ShaderBackend.Wgsl,
            ShaderBackend.Spirv => ShaderBackend.Wgsl,
            _ => ShaderBackend.CSharp,
        };
        DrainInFlightFrames();
        ApplyShaderBackend(next);
        if (!_accumulation.IsNull) {
            PreparePathTracer();
            ResetAccumulation();
        }
    }
#endif

    private static string FormatShaderBackend(ShaderBackend backend) => backend switch {
        ShaderBackend.CSharp => "C# IL",
        ShaderBackend.Spirv => "SPIR-V",
        _ => "WGSL",
    };

    private WgpuHandle<WGPURenderPipeline> CreateRenderPipeline(
        WgpuHandle<WGPUShaderModule> vertexShader,
        string vertexEntryPoint,
        WgpuHandle<WGPUShaderModule> fragmentShader,
        string fragmentEntryPoint,
        WGPUTextureFormat targetFormat)
    {
        using var vertexEntry = new NativeString(vertexEntryPoint);
        using var fragmentEntry = new NativeString(fragmentEntryPoint);

        var colorTarget = new WGPUColorTargetState {
            NextInChain = null,
            Format = targetFormat,
            Blend = null,
            WriteMask = WGPUColorWriteMask.All,
        };
        var fragment = new WGPUFragmentState {
            NextInChain = null,
            Module = Pointer(fragmentShader),
            EntryPoint = fragmentEntry.View,
            ConstantCount = 0,
            Constants = null,
            TargetCount = 1,
            Targets = &colorTarget,
        };
        var descriptor = new WGPURenderPipelineDescriptor {
            NextInChain = null,
            Label = default,
            Layout = Pointer(_pipelineLayout),
            Vertex = new WGPUVertexState {
                NextInChain = null,
                Module = Pointer(vertexShader),
                EntryPoint = vertexEntry.View,
                ConstantCount = 0,
                Constants = null,
                BufferCount = 0,
                Buffers = null,
            },
            Primitive = new WGPUPrimitiveState {
                NextInChain = null,
                Topology = WGPUPrimitiveTopology.TriangleList,
                StripIndexFormat = WGPUIndexFormat.Undefined,
                FrontFace = WGPUFrontFace.CCW,
                CullMode = WGPUCullMode.None,
                UnclippedDepth = 0,
            },
            DepthStencil = null,
            Multisample = new WGPUMultisampleState {
                NextInChain = null,
                Count = 1,
                Mask = uint.MaxValue,
                AlphaToCoverageEnabled = 0,
            },
            Fragment = &fragment,
        };
        return Wgpu.CreateRenderPipeline(_device, in descriptor);
    }

    private bool ResizeIfNeeded(bool force = false)
    {
        var size = GetFramebufferSize();
        if (size.Width <= 0 || size.Height <= 0) {
            return false;
        }
        var scale = System.Math.Min(1d, System.Math.Sqrt(_maxPixels / ((double)size.Width * size.Height)));
        var width = System.Math.Max(1, (int)(size.Width * scale));
        var height = System.Math.Max(1, (int)(size.Height * scale));
        if (!force && width == _framebufferWidth && height == _framebufferHeight) {
            return true;
        }

        if (!RetireFrames(drain: true)) return false;
        ReleaseAccumulationResources();
        _framebufferWidth = width;
        _framebufferHeight = height;

        CreateAccumulationResources();
        ResetAccumulation();
        return true;
    }

    private void CreateAccumulationResources()
    {
        _accumulationSize = checked((ulong)_framebufferWidth * (ulong)_framebufferHeight * 16);
        var descriptor = WGPUBufferDescriptor.Default;
        descriptor.Usage = WGPUBufferUsage.Storage;
        descriptor.Size = _accumulationSize;
        _accumulation = Wgpu.CreateBuffer(_device, in descriptor);

        var entries = stackalloc WGPUBindGroupEntry[2];
        entries[0] = new WGPUBindGroupEntry {
            Binding = 0, Buffer = Pointer(_accumulation), Size = _accumulationSize,
        };
        entries[1] = new WGPUBindGroupEntry {
            Binding = 1, Buffer = Pointer(_uniformBuffer), Size = k_UniformSize,
        };
        var group = WGPUBindGroupDescriptor.Default;
        group.Layout = Pointer(_bindGroupLayout);
        group.EntryCount = 2;
        group.Entries = entries;
        _presentationGroup = Wgpu.CreateBindGroup(_device, in group);
        PreparePathTracer();
    }

    private bool RetireFrames(bool drain)
    {
        while (_frames.TryPeek(out var frame) && frame.IsCompleted)
            _frames.Dequeue().GetAwaiter().GetResult();
        return drain ? _frames.Count == 0 : _frames.Count < k_InFlight;
    }

    private bool RenderFrame()
    {
        if (!RetireFrames(drain: false) ||
            !_target!.TryAcquireFrame(_framebufferWidth, _framebufferHeight, out var output)) return false;
        using (output) {
            var frame = _pathProgram!.SubmitAsync(DispatchPathTracer);
            if (frame.IsCompleted) frame.GetAwaiter().GetResult();
            else _frames.Enqueue(frame);
            UpdateRenderGraph(output.Texture);
            _renderGraphWorld!.ExecuteWgpuRenderGraph();
            output.Present();
            _frameIndex++;
        }
        return true;
    }

    private ReadOnlyMemory<byte> GetUniforms()
    {
        var target = new Vector3(0.0f, 0.96f, 0.0f);
        var horizontalDistance = MathF.Cos(_cameraPitch) * _cameraDistance;
        var position = target + new Vector3(
            MathF.Sin(_cameraYaw) * horizontalDistance,
            MathF.Sin(_cameraPitch) * _cameraDistance,
            MathF.Cos(_cameraYaw) * horizontalDistance);

        var uniforms = new PathTracerUniforms {
            CameraPositionExposure = new Vector4(position, _exposure),
            CameraTargetFov = new Vector4(target, MathF.PI / 4.0f),
            ResolutionFrameSampleCount = new Vector4(
                _framebufferWidth,
                _framebufferHeight,
                _frameIndex,
                _samplesPerFrame),
            RenderSettingsPresentation = new Vector4(
                _maxBounces,
                _aperture,
                _focusDistance,
                IsSrgb(_surfaceFormat) ? 1.0f : 0.0f),
        };
        var bytes = _parameters[_parameterIndex];
        _parameterIndex = (_parameterIndex + 1) % k_InFlight;
        MemoryMarshal.Write(bytes, in uniforms);
        return bytes;
    }

    private void HandleInput(float deltaTime)
    {
        if (Pressed(Key.Escape) || IsDown(Key.Escape)) {
            RequestClose();
        }

        if (UiCapturesKeyboard()) {
            _downKeys.Clear();
            _pressedKeys.Clear();
        }

#if !BROWSER
        if (Pressed(Key.M)) {
            CycleShaderBackend();
            return;
        }
#endif

        var cameraChanged = false;
        var orbitStep = 0.8f * deltaTime;
        var dollyStep = 1.25f * deltaTime;

        if (IsDown(Key.Left)) {
            _cameraYaw -= orbitStep;
            cameraChanged = true;
        }
        if (IsDown(Key.Right)) {
            _cameraYaw += orbitStep;
            cameraChanged = true;
        }
        if (IsDown(Key.Up)) {
            _cameraPitch = System.Math.Clamp(_cameraPitch + orbitStep, -0.42f, 0.42f);
            cameraChanged = true;
        }
        if (IsDown(Key.Down)) {
            _cameraPitch = System.Math.Clamp(_cameraPitch - orbitStep, -0.42f, 0.42f);
            cameraChanged = true;
        }
        if (IsDown(Key.W)) {
            _cameraDistance = System.Math.Clamp(_cameraDistance - dollyStep, 2.45f, 5.0f);
            if (_lockFocus) {
                _focusDistance = _cameraDistance;
            }
            cameraChanged = true;
        }
        if (IsDown(Key.S)) {
            _cameraDistance = System.Math.Clamp(_cameraDistance + dollyStep, 2.45f, 5.0f);
            if (_lockFocus) {
                _focusDistance = _cameraDistance;
            }
            cameraChanged = true;
        }

        var increaseExposure = Pressed(Key.Equal) | Pressed(Key.KeypadAdd);
        var decreaseExposure = Pressed(Key.Minus) | Pressed(Key.KeypadSubtract);
        if (increaseExposure) {
            _exposure = System.Math.Clamp(_exposure + 0.1f, 0.2f, 4.0f);
        }
        if (decreaseExposure) {
            _exposure = System.Math.Clamp(_exposure - 0.1f, 0.2f, 4.0f);
        }

        var settingsChanged = false;
        if (Pressed(Key.RightBracket)) {
            _samplesPerFrame = System.Math.Clamp(_samplesPerFrame + 1, 1, 8);
            settingsChanged = true;
        }
        if (Pressed(Key.LeftBracket)) {
            _samplesPerFrame = System.Math.Clamp(_samplesPerFrame - 1, 1, 8);
            settingsChanged = true;
        }
        if (Pressed(Key.Period)) {
            _maxBounces = System.Math.Clamp(_maxBounces + 1, 1, 12);
            settingsChanged = true;
        }
        if (Pressed(Key.Comma)) {
            _maxBounces = System.Math.Clamp(_maxBounces - 1, 1, 12);
            settingsChanged = true;
        }
        if (Pressed(Key.P)) {
            _aperture = System.Math.Clamp(_aperture + 0.003f, 0.0f, 0.05f);
            settingsChanged = true;
        }
        if (Pressed(Key.O)) {
            _aperture = System.Math.Clamp(_aperture - 0.003f, 0.0f, 0.05f);
            settingsChanged = true;
        }

        if (cameraChanged || settingsChanged || Pressed(Key.R)) {
            ResetAccumulation();
        }
    }

    private bool IsDown(Key key) => _downKeys.Contains(key);

    private bool Pressed(Key key) => _pressedKeys.Remove(key);

    private void ResetAccumulation()
    {
        _frameIndex = 0;
    }

    private void UpdateWindowTitle(double currentTime)
    {
        if (currentTime - _lastTitleUpdate < 0.25) {
            return;
        }

        _lastTitleUpdate = currentTime;
        SetWindowTitle(
            $"Cornell Box · {FormatShaderBackend(_shaderBackend)} · {_frameIndex * (uint)_samplesPerFrame:N0} spp · "
                + $"{_maxBounces} bounces · exposure {_exposure:0.0} · aperture {_aperture:0.000}");
    }

    private void DrainInFlightFrames()
    {
#if !BROWSER
        while (_frames.TryPeek(out var pending)) {
            while (!pending.IsCompleted) {
                Wgpu.ProcessEvents(_instance);
                Thread.Yield();
            }
            _frames.Dequeue().GetAwaiter().GetResult();
        }
#endif
    }

    private void ReleaseAccumulationResources()
    {
        if (_pathProgram is { } program) {
            program.DisposeAsync().GetAwaiter().GetResult();
            _pathProgram = null;
        }
        Wgpu.Release(ref _presentationGroup);
        Wgpu.Release(ref _accumulation);
    }

    public void Dispose()
    {
        if (_disposed) {
            return;
        }
        _disposed = true;
        DrainInFlightFrames();

        ReleaseAccumulationResources();
        DisposeRenderGraph();
        DisposeUi();
        Wgpu.Release(ref _presentationPipeline);
        Wgpu.Release(ref _pipelineLayout);
        Wgpu.Release(ref _bindGroupLayout);
        Wgpu.Release(ref _uniformBuffer);
        _target?.Dispose();
        Wgpu.Release(ref _queue);
        if (!_device.IsNull) {
            Wgpu.DestroyDevice(_device);
        }
        Wgpu.Release(ref _device);
        Wgpu.Release(ref _adapter);
        Wgpu.Release(ref _surface);
        Wgpu.Release(ref _instance);

        DisposeWindow();
    }

    private static bool IsSrgb(WGPUTextureFormat format) => format is
        WGPUTextureFormat.BGRA8UnormSrgb or WGPUTextureFormat.RGBA8UnormSrgb;

    private static T* Pointer<T>(WgpuHandle<T> handle)
        where T : unmanaged => (T*)handle.DangerousGetHandle();

    [StructLayout(LayoutKind.Sequential)]
    private struct PathTracerUniforms
    {
        public Vector4 CameraPositionExposure;
        public Vector4 CameraTargetFov;
        public Vector4 ResolutionFrameSampleCount;
        public Vector4 RenderSettingsPresentation;
    }

    private readonly record struct SurfaceInfo(
        WGPUTextureFormat Format,
        WGPUCompositeAlphaMode AlphaMode,
        WGPUPresentMode PresentMode);

    private sealed class NativeString : IDisposable
    {
        private nint _memory;

        public NativeString(string value)
        {
            _memory = Marshal.StringToCoTaskMemUTF8(value);
            View = new WGPUStringView {
                Data = (byte*)_memory,
                Length = (nuint)Encoding.UTF8.GetByteCount(value),
            };
        }

        public WGPUStringView View { get; }

        public void Dispose()
        {
            if (_memory == 0) {
                return;
            }

            Marshal.FreeCoTaskMem(_memory);
            _memory = 0;
        }
    }
}
