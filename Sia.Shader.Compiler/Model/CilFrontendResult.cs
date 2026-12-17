using Sia.Shader.Compiler.Diagnostics;

namespace Sia.Shader.Compiler.Model;

public sealed record CilFrontendResult(
    IReadOnlyList<ShaderKernel> Kernels,
    IReadOnlyList<CompilationDiagnostic> Diagnostics)
{
    public bool Succeeded => Diagnostics.All(static diagnostic =>
        diagnostic.Severity != CompilationDiagnosticSeverity.Error);

    internal void ThrowIfFailed()
    {
        if (Succeeded) return;
        throw new ShaderCompilationException(Diagnostics
            .Where(static diagnostic => diagnostic.Severity == CompilationDiagnosticSeverity.Error)
            .ToArray());
    }
}
