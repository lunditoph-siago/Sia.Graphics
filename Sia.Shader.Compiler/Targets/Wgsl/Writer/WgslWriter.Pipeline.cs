using Sia.Shader.Compiler.Translation.Back;
using Sia.Shader.Compiler.Translation.IR;
using Sia.Shader.Compiler.Translation.IR.ControlFlow;

namespace Sia.Shader.Compiler.Wgsl;

public static partial class WgslWriter
{
    public static string Write(Module module, ShaderTarget target)
        => ShaderOutputPipeline.Write(module, target, WgslBackend.Instance);

    public static string WriteCanonical(CanonicalModule module, ShaderTarget target)
        => ShaderOutputPipeline.WriteCanonical(module, target, WgslBackend.Instance);
}
