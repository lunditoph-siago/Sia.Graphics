namespace Sia.Shader.Compiler.Translation;

public readonly record struct SourceSpan(int Start, int Length)
{
    public int End => checked(Start + Length);
}

public enum DiagnosticStage { SpirvParse, WgslParse, Validation, SpirvWrite, WgslWrite }

public sealed record ShaderDiagnostic(
    DiagnosticStage Stage,
    string Message,
    SourceSpan Span = default);

public sealed class ShaderException(
    DiagnosticStage stage,
    string message,
    SourceSpan span = default)
    : Exception($"{stage}: {message}")
{
    public ShaderDiagnostic Diagnostic { get; } = new(stage, message, span);
}
