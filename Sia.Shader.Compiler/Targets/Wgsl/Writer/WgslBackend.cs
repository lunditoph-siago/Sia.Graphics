using Sia.Shader.Compiler.Translation;
using Sia.Shader.Compiler.Translation.Back;
using Sia.Shader.Compiler.Translation.IR;
using Sia.Shader.Compiler.Translation.IR.ControlFlow;
using Sia.Shader.Compiler.Translation.Legalization;
using Sia.Shader.Compiler.Translation.Proc;
using Sia.Shader.Compiler.Translation.Valid;

namespace Sia.Shader.Compiler.Wgsl;

public sealed class WgslBackend : IShaderBackend<Module, string>
{
    public static readonly WgslBackend Instance = new();

    private WgslBackend() { }

    public void ValidateInput(Module module, ShaderTarget target)
        => WgslTargetValidator.Instance.ValidateModule(module, target);

    public void ValidateInput(CanonicalModule module, ShaderTarget target)
        => WgslTargetValidator.Instance.ValidateModule(module, target);

    public void ValidatePrepared(Module module, ShaderTarget target)
        => ValidateInput(module, target);

    public string Emit(Module module) => WgslWriter.Emit(module);

    public void ValidateArtifact(string artifact, ShaderTarget target)
    {
        if (target.AllowedWgslEnables is not { } allowed) return;
        foreach (var line in artifact.Split('\n').Where(l => l.StartsWith("enable ", StringComparison.Ordinal))) {
            var enable = line[7..].Trim().TrimEnd(';');
            if (!allowed.Any(a => StringComparer.Ordinal.Equals(a, enable))) throw new ShaderException(DiagnosticStage.WgslWrite, "Target does not allow WGSL enable " + enable + ".");
        }
    }

    public Module Prepare(CanonicalModule canonical, ShaderTarget target)
    {
        ModuleValidator.Validate(canonical, native: true);
        canonical = ShaderValueLowering.Run(canonical);
        canonical = WgslEntryPointLowering.Run(canonical);
        canonical = TargetHelperLowering.Run(canonical, taskDispatch: true);
        canonical = CanonicalReferenceLowering.Run(canonical);
        canonical = CollectiveReadRecovery.Run(canonical);
        canonical = WgslUniformInputLowering.Run(canonical);
        UniformityAnalysis.Validate(canonical.Declarations, canonical.Functions, DiagnosticStage.WgslWrite);
        canonical = WgslTerminationLowering.Run(canonical);
        canonical = WgslImageAtomicLowering.Run(canonical);
        canonical = WgslValueLowering.Run(canonical);
        var module = StructuredControlFlowLowering.Run(canonical, compactValues: true);
        if (canonical.Functions.Values.SelectMany(static graph => graph.Blocks)
            .SelectMany(static block => block.Instructions)
            .Any(static instruction => instruction.Operation is ValueOperation.Builtin builtin
                && SubgroupBuiltins.Contains(builtin.Function))) {
            module.Enables.Add("subgroups");
        }
        return LowerWgslModule(module);
    }

    private static Module LowerWgslModule(Module module)
    {
        UniformityAnalysis.Validate(module, DiagnosticStage.WgslWrite);
        ModuleValidator.Validate(module);
        PointerAliasAnalysis.Validate(module, DiagnosticStage.WgslWrite);
        module = QueryStateLowering.Run(module);
        ModuleValidator.Validate(module);
        module = WgslMemoryLowering.Run(module);
        ModuleValidator.Validate(module);
        if (module.Constants.Any(c => (c.IsOverride || c.IsSpecialization)
            && c.Type is ShaderType.Scalar { Kind: ScalarKind.Sint or ScalarKind.Uint, Width: 8 }))
            throw new ShaderException(DiagnosticStage.WgslWrite, "64-bit integer specialization constants require PipelineConstantResolver resolution before WGSL writing.");
        module = WgslLayoutLowering.Run(module);
        ModuleValidator.Validate(module);
        UniformityAnalysis.Validate(module, DiagnosticStage.WgslWrite);
        PointerAliasAnalysis.Validate(module, DiagnosticStage.WgslWrite);
        module = WgslBuiltinNameLowering.Run(module);
        module = WgslLetPromotion.Run(module);
        ModuleValidator.Validate(module);
        return module;
    }
}
