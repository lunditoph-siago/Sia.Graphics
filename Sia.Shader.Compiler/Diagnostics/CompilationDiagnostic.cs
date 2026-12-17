namespace Sia.Shader.Compiler.Diagnostics;

public sealed record CompilationDiagnostic(
    string Id,
    CompilationDiagnosticSeverity Severity,
    string Message,
    string Method,
    int? IlOffset = null);
