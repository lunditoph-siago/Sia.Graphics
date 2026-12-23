using Sia.Shader.Compiler.Wgsl;

namespace Sia.Shader.Compiler.Tests.Support;

internal static class ShaderTranslation
{
    // This exercises WGSL lowering directly; it does not pass through SPIR-V.
    internal static string NormalizeWgsl(string source)
        => WgslWriter.Write(WgslReader.Parse(source), ShaderTarget.Default);
}
