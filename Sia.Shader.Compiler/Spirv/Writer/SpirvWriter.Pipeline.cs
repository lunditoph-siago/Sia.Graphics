using Sia.Shader.Compiler.Translation;
using Sia.Shader.Compiler.Translation.Back;
using Sia.Shader.Compiler.Translation.IR;
using Sia.Shader.Compiler.Translation.IR.ControlFlow;
using Sia.Shader.Compiler.Translation.Legalization;
using Sia.Shader.Compiler.Translation.Proc;
using Sia.Shader.Compiler.Translation.Valid;

namespace Sia.Shader.Compiler.Spirv;

public static partial class SpirvWriter
{
    public static byte[] Write(Module module, ShaderTarget target, SpirvWriteOptions? options = null) => WriteModule(module, target, options).ToBytes();

    public static uint[] WriteWords(Module module, ShaderTarget target, SpirvWriteOptions? options = null) => WriteModule(module, target, options).ToWords();

    public static CanonicalModule PrepareCanonical(CanonicalModule canonical, SpirvWriteOptions? options = null)
    {
        ModuleValidator.Validate(canonical, native: true);
        canonical = ShaderValueLowering.Run(canonical);
        if (options?.PipelineConstants is { } values) {
            canonical = PipelineConstantResolver.Resolve(canonical, values);
        }
        canonical = TargetHelperLowering.Run(canonical);
        canonical = CanonicalReferenceLowering.Run(canonical, lowerPointers: false);
        canonical = InvocationTerminationControlFlow.PrepareSpirv(canonical, DiagnosticStage.SpirvWrite);
        canonical = SpirvRayQueryLowering.Run(canonical);
        return SpirvIntegerArithmeticLowering.Run(canonical, options?.EmitIntegerDivisionChecks ?? true);
    }

    internal static byte[] WriteCanonical(CanonicalModule module, ShaderTarget target, SpirvWriteOptions? options)
    {
        var backend = options is null ? SpirvBackend.Default : new SpirvBackend(options);
        backend.ValidateInput(module, target);
        ModuleValidator.Validate(module);
        return ShaderOutputPipeline.WriteCanonical(module, target, backend).ToBytes();
    }

    private static SpirvBinary WriteModule(Module module, ShaderTarget target, SpirvWriteOptions? options)
        => ShaderOutputPipeline.Write(module, target, options is null ? SpirvBackend.Default : new SpirvBackend(options));
}
