using Sia.Shader.Compiler.IL;
using Sia.Shader.Compiler.Legalization;
using Sia.Shader.Compiler.Spirv;
using Sia.Shader.Compiler.Translation.IR;
using Sia.Shader.Compiler.Translation.Legalization;
using Sia.Shader.Compiler.Wgsl;

namespace Sia.Shader.Compiler;

public sealed class ShaderCompiler
{
    public string CompileWgsl(ShaderCompilationRequest request)
        => WgslWriter.Write(CompileModule(request), request.Target);

    public byte[] CompileSpirv(ShaderCompilationRequest request, SpirvWriteOptions? options = null)
        => SpirvWriter.Write(CompileModule(request), request.Target, options);

    public Module CompileModule(ShaderCompilationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Target);
        request.Target.Validate();
        var frontend = new CilFrontend().Analyze(request.AssemblyImage, request.IntrinsicImage);
        frontend.ThrowIfFailed();
        var kernel = frontend.Kernels.SingleOrDefault(k => k.MetadataToken == request.MetadataToken)
            ?? throw new ArgumentException("Token does not identify a shader entry point in the supplied assembly.", nameof(request.MetadataToken));
        ShaderTargetValidator.ValidateStage(request.Target, kernel.Stage);
        var (plan, layout) = new ShaderLegalizationPlanner().ResolveWithLayout(
            kernel, request.Target.ResourceLimits, request.Target.KernelAbi);
        return RuntimeShaderLowering.Run(request.AssemblyImage, request.IntrinsicImage, plan.Kernel, layout);
    }
}
