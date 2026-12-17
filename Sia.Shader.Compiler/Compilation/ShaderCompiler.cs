using Sia.Shader.Compiler.IL;
using Sia.Shader.Compiler.Legalization;
using Sia.Shader.Compiler.Model;
using Sia.Shader.Compiler.Spirv;
using Sia.Shader.Compiler.Translation.IR;
using Sia.Shader.Compiler.Translation.IR.ControlFlow;
using Sia.Shader.Compiler.Translation.Legalization;
using Sia.Shader.Compiler.Wgsl;

namespace Sia.Shader.Compiler;

public sealed class ShaderCompiler
{
    public string CompileWgsl(ShaderCompilationRequest request)
    {
        var module = Prepare(request);
        return RuntimeShaderLowering.TryPrepareDirectOutput(module)
            ? WgslWriter.WriteCanonical(module, request.Target)
            : WgslWriter.Write(StructuredModuleLowering.Run(module), request.Target);
    }

    public byte[] CompileSpirv(ShaderCompilationRequest request, SpirvWriteOptions? options = null)
    {
        var module = Prepare(request);
        return RuntimeShaderLowering.TryPrepareDirectOutput(module)
            ? SpirvWriter.WriteCanonical(module, request.Target, options)
            : SpirvWriter.Write(StructuredModuleLowering.Run(module), request.Target, options);
    }

    public Module CompileModule(ShaderCompilationRequest request)
        => StructuredModuleLowering.Run(Prepare(request));

    public Module CompileModule(ShaderCompilationRequest request, ShaderKernel kernel)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(kernel);
        if (kernel.MetadataToken != request.MetadataToken)
            throw new ArgumentException("Kernel token does not match the compilation request.", nameof(kernel));
        return StructuredModuleLowering.Run(Prepare(request, kernel));
    }

    private static CanonicalModule Prepare(ShaderCompilationRequest request, ShaderKernel? kernel = null)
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
        var (plan, layout) = new ShaderLegalizationPlanner().ResolveWithLayout(
            kernel, request.Target.ResourceLimits, request.Target.KernelAbi);
        return RuntimeShaderLowering.Prepare(request.AssemblyImage, request.IntrinsicImage, plan.Kernel, layout);
    }
}
