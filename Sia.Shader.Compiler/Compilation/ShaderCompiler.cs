using Sia.Shader.Compiler.IL;
using Sia.Shader.Compiler.Legalization;
using Sia.Shader.Compiler.Model;
using Sia.Shader.Compiler.Spirv;
using Sia.Shader.Compiler.Translation.Back;
using Sia.Shader.Compiler.Translation.IR;
using Sia.Shader.Compiler.Translation.IR.ControlFlow;
using Sia.Shader.Compiler.Translation.Legalization;
using Sia.Shader.Compiler.Wgsl;

namespace Sia.Shader.Compiler;

public sealed class ShaderCompiler
{
    public ComputeCoroutineCompilation CompileCoroutine(ShaderCompilationRequest request)
    {
        var (kernel, layout) = Resolve(request, null);
        if (kernel.Stage != ShaderStage.Compute)
            throw new ArgumentException("Expected a compute entry point.", nameof(request));
        return RuntimeShaderLowering.CompileCoroutine(request, kernel, layout);
    }

    public ComputeShaderCompilation CompileCompute(ShaderCompilationRequest request)
    {
        var (module, kernel, layout) = Prepare(request);
        if (kernel.Stage != ShaderStage.Compute)
            throw new ArgumentException("Expected a compute entry point.", nameof(request));
        return new(StructuredModuleLowering.Run(module), request.Target, kernel, layout);
    }

    public string CompileWgsl(ShaderCompilationRequest request)
        => Compile(request, WgslBackend.Instance);

    public byte[] CompileSpirv(ShaderCompilationRequest request, SpirvWriteOptions? options = null)
        => Compile(request, options is null ? SpirvBackend.Default : new SpirvBackend(options)).ToBytes();

    public TArtifact Compile<TPrepared, TArtifact>(ShaderCompilationRequest request, IShaderBackend<TPrepared, TArtifact> backend)
    {
        ArgumentNullException.ThrowIfNull(backend);
        var module = Prepare(request).Module;
        return RuntimeShaderLowering.TryPrepareDirectOutput(module)
            ? ShaderOutputPipeline.WriteCanonical(module, request.Target, backend)
            : ShaderOutputPipeline.Write(StructuredModuleLowering.Run(module), request.Target, backend);
    }

    public Module CompileModule(ShaderCompilationRequest request)
        => StructuredModuleLowering.Run(Prepare(request).Module);

    public Module CompileModule(ShaderCompilationRequest request, ShaderKernel kernel)
        => CompileModule(request, kernel, out _);

    internal static Module CompileModule(ShaderCompilationRequest request, ShaderKernel kernel, out KernelAbiLayout layout,
        CompilationSession? session = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(kernel);
        if (kernel.MetadataToken != request.MetadataToken)
            throw new ArgumentException("Kernel token does not match the compilation request.", nameof(kernel));
        (var module, _, layout) = Prepare(request, kernel, session);
        return StructuredModuleLowering.Run(module);
    }

    private static (CanonicalModule Module, ShaderKernel Kernel, KernelAbiLayout Layout) Prepare(
        ShaderCompilationRequest request, ShaderKernel? kernel = null, CompilationSession? session = null)
    {
        var (resolved, layout) = Resolve(request, kernel);
        var module = session is null
            ? RuntimeShaderLowering.Prepare(request.AssemblyImage, request.IntrinsicImage, resolved, layout)
            : session.Prepare(resolved, layout);
        return (module, resolved, layout);
    }

    private static (ShaderKernel, KernelAbiLayout) Resolve(ShaderCompilationRequest request, ShaderKernel? kernel)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Target);
        request.Target.Validate();
        if (kernel is null) {
            var frontend = new CilFrontend().Analyze(request.AssemblyImage, request.IntrinsicImage);
            frontend.ThrowIfFailed();
            kernel = frontend.Kernels.SingleOrDefault(k => k.MetadataToken == request.MetadataToken)
                ?? throw new ArgumentException("Token does not identify a shader entry point in the supplied assembly.", nameof(request.MetadataToken));
        }
        request.Target.ValidateStage(kernel.Stage);
        var (plan, abi) = new ShaderLegalizationPlanner().ResolveWithLayout(
            kernel, request.Target.ResourceLimits, request.Target.KernelAbi);
        return (plan.Kernel, abi);
    }
}
