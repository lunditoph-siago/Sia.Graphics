using Sia.Shader.Compiler.Diagnostics;

namespace Sia.Shader.Compiler;

public sealed class ShaderCompilationException : Exception
{
    public ShaderCompilationException(IReadOnlyList<CompilationDiagnostic> diagnostics)
        : base(CreateMessage(diagnostics))
    {
        Diagnostics = diagnostics;
    }

    public ShaderCompilationException(string message)
        : base(message)
    {
        Diagnostics = [];
    }

    internal ShaderCompilationException(CompilationDiagnostic error, IntrinsicKind intrinsic, string element, string callerKey)
        : base($"{error.Method} IL_{error.IlOffset:X4}: error {error.Id}: {error.Message}")
    {
        Diagnostics = [error];
        Atomic = (intrinsic, element, callerKey);
    }

    internal (IntrinsicKind Operation, string Element, string CallerKey)? Atomic { get; }

    public IReadOnlyList<CompilationDiagnostic> Diagnostics { get; }

    private static string CreateMessage(IReadOnlyList<CompilationDiagnostic> diagnostics) =>
        string.Join(Environment.NewLine, diagnostics.Select(static diagnostic => diagnostic.ToString()));
}
