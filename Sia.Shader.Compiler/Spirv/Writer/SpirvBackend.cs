using Sia.Shader.Compiler.Translation;
using Sia.Shader.Compiler.Translation.Back;
using Sia.Shader.Compiler.Translation.IR;
using Sia.Shader.Compiler.Translation.IR.ControlFlow;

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
        var canonical = SpirvWriter.PrepareCanonical(module, options);
        return SpirvEntryPointLowering.Run(canonical, options.AdjustCoordinateSpace, options.ClampFragmentDepth,
            options.ZeroInitializeWorkgroupMemory, options.UseLocalSizeId, target.Spirv.Version);
    }

    public void ValidatePrepared(SpirvEntryPointLowering.Result module, ShaderTarget target)
        => SpirvTargetValidator.Instance.ValidateModule(module.PhysicalLayout.Canonical, target);

    public SpirvBinary Emit(SpirvEntryPointLowering.Result module) => SpirvWriter.Emit(module);

    public void ValidateArtifact(SpirvBinary artifact, ShaderTarget target)
        => artifact.Validate(target.Spirv);
}
