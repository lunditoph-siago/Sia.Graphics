using Sia.Shader.Compiler.Diagnostics;

namespace Sia.Shader.Compiler;

public sealed class ShaderCompilationException(string message) : Exception(message)
{
    public ShaderCompilationException(IReadOnlyList<CompilationDiagnostic> diagnostics)
        : this(string.Join(
            Environment.NewLine,
            diagnostics.Select(static diagnostic => diagnostic.ToString())))
    {
        Diagnostics = Array.AsReadOnly(diagnostics.ToArray());
    }

    public IReadOnlyList<CompilationDiagnostic> Diagnostics { get; } = [];
}
