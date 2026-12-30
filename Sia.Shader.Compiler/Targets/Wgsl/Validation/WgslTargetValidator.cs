using Sia.Shader.Compiler.Translation;
using Sia.Shader.Compiler.Translation.IR;
using Sia.Shader.Compiler.Translation.IR.ControlFlow;
using Sia.Shader.Compiler.Translation.Valid;

namespace Sia.Shader.Compiler.Wgsl;

internal sealed class WgslTargetValidator : ShaderTargetValidator
{
    public static readonly WgslTargetValidator Instance = new();

    protected override void ValidateTarget(Module module, ShaderTarget target)
    {
        target.ValidateForWgsl();
        foreach (var function in module.Functions) {
            if (function.Stage != null && ShaderIdentifiers.IsWgslReserved(function.Name))
                throw new ShaderException(DiagnosticStage.WgslWrite, $"Entry name '{function.Name}' is reserved in WGSL.");
        }
        if (target.AllowedWgslEnables is { } allowed && module.Enables.Any(e => !allowed.Any(a => StringComparer.Ordinal.Equals(a, e))))
            throw new ShaderException(DiagnosticStage.WgslWrite, "Target does not allow a requested WGSL enable.");
    }

    protected override void ValidateInstruction(
        ControlFlowInstruction instruction,
        ShaderTarget target)
    {
        if (instruction.Operation is ValueOperation.HelperInvocation) throw UnsupportedQuery(instruction.Span);
    }

    protected override void ValidateExpression(Expression expression, ShaderTarget target)
    {
        if (expression is Expression.HelperInvocation) throw UnsupportedQuery(expression.Span);
    }

    private static ShaderException UnsupportedQuery(SourceSpan span) =>
        new(DiagnosticStage.WgslWrite, "Dynamic helper invocation queries cannot be represented in WGSL.", span);
}
