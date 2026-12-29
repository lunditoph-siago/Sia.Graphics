using Sia.Shader.Compiler.Diagnostics;

namespace Sia.Shader.Compiler;

public sealed class ShaderCompilationException : Exception
{
    public ShaderCompilationException(IReadOnlyList<CompilationDiagnostic> diagnostics)
        : base(string.Join(Environment.NewLine, diagnostics.Select(static diagnostic => diagnostic.ToString())))
    {
        Diagnostics = Array.AsReadOnly(diagnostics.ToArray());
    }

    public ShaderCompilationException(string message)
        : base(message)
    {
        Diagnostics = [];
    }

    public IReadOnlyList<CompilationDiagnostic> Diagnostics { get; }
}
