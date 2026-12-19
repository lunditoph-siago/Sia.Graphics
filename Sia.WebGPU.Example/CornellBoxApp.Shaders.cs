using Sia.Graphics.Compute;
using Sia.Shader.Compiler;
using Sia.Shader.Compiler.Spirv;
using Sia.Shader.Compiler.Translation;
using Sia.Shader.Compiler.Translation.IR;
using Sia.Shader.Compiler.Wgsl;

namespace Sia.WebGPU.Example;

internal sealed partial class CornellBoxApp
{
    private enum ShaderBackend
    {
        CSharp,
        Spirv,
        Wgsl,
    }

    private sealed record ShaderModules(CompiledComputeShader Compute, Module Vertex, Module Fragment);
    private sealed record ShaderSources(CompiledComputeShader Compute, string Vertex, string? Fragment);

    private readonly Dictionary<ShaderBackend, Task<ShaderSources>> _shaders = [];
    private readonly Dictionary<ShaderBackend, PathPipeline> _pipelines = [];
    private Lazy<ShaderModules> _modules = null!;
    private ShaderBackend _requestedBackend;
    private ShaderBackend _shaderBackend;
    private PathPipeline? _activePipeline;

    private void InitializeShaders(byte[] assembly, byte[] intrinsics, ShaderBackend backend)
    {
        _modules = new(() => CompileModules(assembly, intrinsics));
        _shaderBackend = backend;
        RequestShaders(backend);
    }

    private static ShaderModules CompileModules(byte[] assembly, byte[] intrinsics)
    {
        var frontend = new CilFrontend().Analyze(assembly, intrinsics);
        frontend.ThrowIfFailed();
        var compiler = new ShaderCompiler();
        Module Compile(string entry)
        {
            var kernel = frontend.Kernels.Single(k => k.Name == entry);
            return compiler.CompileModule(new(assembly, kernel.MetadataToken, intrinsics), kernel);
        }

        return new(
            CompiledComputeShader.FromModule(Compile(nameof(CornellBoxPathTracerShaders.PathCompute)), ShaderTarget.Default),
            Compile(nameof(CornellBoxRasterShaders.FullscreenVertex)),
            Compile(nameof(CornellBoxPathTracerShaders.PresentFragment)));
    }

    private ShaderSources PrepareShaders(ShaderBackend backend)
    {
        if (backend == ShaderBackend.Wgsl) {
            var handwritten = ComputeShaderCompilation.FromWgsl(CornellBoxShaders.Compute);
            return new(new CompiledComputeShader(handwritten), CornellBoxShaders.Source, null);
        }

        var modules = _modules.Value;
        var target = ShaderTarget.Default;
        var compute = backend == ShaderBackend.Spirv
            ? CompiledComputeShader.FromModule(SpirvReader.Parse(modules.Compute.Spirv.Span), target)
            : modules.Compute;
        _ = compute.Wgsl;
        return new(compute, Emit(modules.Vertex), Emit(modules.Fragment));

        string Emit(Module module) => backend == ShaderBackend.Spirv
            ? ShaderTranslator.SpirvToWgsl(SpirvWriter.Write(module, target), target)
            : WgslWriter.Write(module, target);
    }

    private void RequestShaders(ShaderBackend backend)
    {
        _requestedBackend = backend;
        if (!_shaders.ContainsKey(backend))
            _shaders.Add(backend, Task.Run(() => PrepareShaders(backend)));
    }

    private void CycleShaderBackend()
    {
        RequestShaders(_requestedBackend switch {
            ShaderBackend.CSharp => ShaderBackend.Spirv,
            ShaderBackend.Spirv => ShaderBackend.Wgsl,
            _ => ShaderBackend.CSharp,
        });
#if BROWSER
        SetShaderFormat(_requestedBackend.ToString().ToLowerInvariant());
#endif
    }

    private bool UpdateShaders()
    {
        if (_activePipeline is not null && _shaderBackend == _requestedBackend) return true;
        var sources = _shaders[_requestedBackend];
        if (!sources.IsCompleted) return _activePipeline is not null;
        if (!RetireFrames(drain: true)) return false;

        try {
            if (!_pipelines.TryGetValue(_requestedBackend, out var pipeline)) {
                pipeline = CreatePathPipeline(sources.GetAwaiter().GetResult());
                _pipelines.Add(_requestedBackend, pipeline);
            }
            _activePipeline = pipeline;
            _shaderBackend = _requestedBackend;
            ResetAccumulation();
        }
        catch (Exception error) when (_activePipeline is not null) {
            Console.WriteLine($"Failed to prepare {_requestedBackend}: {error.Message}");
            _shaders.Remove(_requestedBackend);
            _requestedBackend = _shaderBackend;
#if BROWSER
            SetShaderFormat(_shaderBackend.ToString().ToLowerInvariant());
#endif
        }
        return true;
    }

    private WgpuHandle<WGPURenderPipeline> CreatePresentationPipeline(ShaderSources sources)
    {
        WgpuHandle<WGPUShaderModule> vertex = default, fragment = default;
        try {
            vertex = Wgpu.CreateWgslShaderModule(_device, sources.Vertex, "Cornell Box vertex");
            if (sources.Fragment is not null)
                fragment = Wgpu.CreateWgslShaderModule(_device, sources.Fragment, "Cornell Box fragment");
            return CreateRenderPipeline(
                vertex, nameof(CornellBoxRasterShaders.FullscreenVertex),
                fragment.IsNull ? vertex : fragment, nameof(CornellBoxPathTracerShaders.PresentFragment),
                _surfaceFormat);
        }
        finally {
            Wgpu.Release(ref fragment);
            Wgpu.Release(ref vertex);
        }
    }

    private static string FormatShaderBackend(ShaderBackend backend) => backend switch {
        ShaderBackend.CSharp => "C# IL",
        ShaderBackend.Spirv => "SPIR-V",
        _ => "WGSL",
    };
}
