using Sia.Shader.Compiler.Wgsl;

namespace Sia.Shader.Compiler.Tests.Support;

internal static class ShaderTranslation
{
    internal static string NormalizeWgsl(string source)
        => WgslWriter.Write(WgslReader.Parse(source), ShaderTarget.Default);
}
