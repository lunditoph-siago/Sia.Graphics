using Sia.Shader.Compiler.Translation.Back;
using Sia.Shader.Compiler.Translation.IR;
using Sia.Shader.Compiler.Translation.IR.ControlFlow;
using Sia.Shader.Compiler.Translation.Legalization;
using Sia.Shader.Compiler.Translation.Valid;

namespace Sia.Shader.Compiler.Wgsl;

public static partial class WgslWriter
{
    public static string Write(Module module, ShaderTarget target)
        => ShaderOutputPipeline.Write(module, target, WgslBackend.Instance);

    internal static string WriteCanonical(CanonicalModule module, ShaderTarget target)
    {
        ShaderTargetValidator.ValidateModule(module, target, wgsl: true);
        ModuleValidator.Validate(module);
        return ShaderOutputPipeline.WriteCanonical(module, target, WgslBackend.Instance);
    }
}
