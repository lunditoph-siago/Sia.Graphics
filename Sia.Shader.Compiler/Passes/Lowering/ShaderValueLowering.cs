using Sia.Shader.Compiler.Translation.IR.ControlFlow;

namespace Sia.Shader.Compiler.Translation.Legalization;

internal static class ShaderValueLowering
{
    public static CanonicalModule Run(CanonicalModule canonical)
    {
        canonical = UndefinedValueLowering.Run(canonical);
        canonical = AtomicStorageLowering.Run(canonical);
        return MatrixStorageLowering.Run(canonical);
    }
}
