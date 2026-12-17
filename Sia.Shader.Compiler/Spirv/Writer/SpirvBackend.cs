using Sia.Shader.Compiler.Translation;
using Sia.Shader.Compiler.Translation.Back;
using Sia.Shader.Compiler.Translation.IR;
using Sia.Shader.Compiler.Translation.IR.ControlFlow;
using Sia.Shader.Compiler.Translation.Legalization;
using Sia.Shader.Compiler.Translation.Proc;
using Sia.Shader.Compiler.Translation.Valid;

namespace Sia.Shader.Compiler.Spirv;

internal sealed class SpirvBackend(SpirvWriteOptions options) : IShaderBackend<SpirvEntryPointLowering.Result, SpirvBinary>
{
    public static readonly SpirvBackend Default = new(new());

    public void ValidateInput(Module module, ShaderTarget target)
    {
        SpirvTargetValidator.Instance.ValidateModule(module, target, resources: false);
        ValidateOptions(target);
    }

    internal void ValidateInput(CanonicalModule module, ShaderTarget target)
    {
        SpirvTargetValidator.Instance.ValidateModule(module, target, resources: false);
        ValidateOptions(target);
    }

    private void ValidateOptions(ShaderTarget target)
    {
        if (options.UseLocalSizeId && target.Spirv.Environment == "vulkan1.2") {
            throw new ShaderException(DiagnosticStage.SpirvWrite,
                "LocalSizeId requires Vulkan 1.3 or an explicit universal target.");
        }
    }

    public SpirvEntryPointLowering.Result Prepare(CanonicalModule module, ShaderTarget target)
    {
        var canonical = PrepareCanonical(module, options.PipelineConstants, options.EmitIntegerDivisionChecks);
        return SpirvEntryPointLowering.Run(canonical, options.AdjustCoordinateSpace, options.ClampFragmentDepth,
            options.ZeroInitializeWorkgroupMemory, options.UseLocalSizeId, target.Spirv.Version);
    }

    public void ValidatePrepared(SpirvEntryPointLowering.Result module, ShaderTarget target)
        => SpirvTargetValidator.Instance.ValidateModule(module.PhysicalLayout.Canonical, target);

    public SpirvBinary Emit(SpirvEntryPointLowering.Result module) => SpirvWriter.Emit(module);

    public void ValidateArtifact(SpirvBinary artifact, ShaderTarget target)
        => artifact.Validate(target.Spirv);

    internal static CanonicalModule PrepareCanonical(CanonicalModule canonical, IReadOnlyDictionary<string, double>? pipelineConstants, bool integerDivisionChecks = true)
    {
        ModuleValidator.Validate(canonical, native: true);
        canonical = ShaderValueLowering.Run(canonical);
        if (pipelineConstants is { } values) {
            canonical = PipelineConstantResolver.Resolve(canonical, values);
        }
        canonical = TargetHelperLowering.Run(canonical);
        canonical = CanonicalReferenceLowering.Run(canonical, lowerPointers: false);
        canonical = InvocationTerminationControlFlow.PrepareSpirv(canonical, DiagnosticStage.SpirvWrite);
        canonical = SpirvRayQueryLowering.Run(canonical);
        return SpirvIntegerArithmeticLowering.Run(canonical, integerDivisionChecks);
    }
}
