using System.Collections.Immutable;

namespace Sia.Shader.Compiler.Diagnostics;

public sealed record AtomicDiagnostic(
    IntrinsicKind Operation,
    string Element,
    int CallerArity,
    ImmutableArray<string> ParameterTypes);

public sealed record CompilationDiagnostic(
    string Id,
    CompilationDiagnosticSeverity Severity,
    string Message,
    string Method,
    int? IlOffset = null)
{
    public AtomicDiagnostic? Atomic { get; init; }

    public override string ToString()
    {
        var location = IlOffset is int offset ? $"{Method} IL_{offset:X4}" : Method;
        return $"{location}: {Severity.ToString().ToLowerInvariant()} {Id}: {Message}";
    }
}
