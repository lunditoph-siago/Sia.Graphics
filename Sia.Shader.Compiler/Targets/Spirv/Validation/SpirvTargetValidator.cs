using Sia.Shader.Compiler.Translation;
using Sia.Shader.Compiler.Translation.IR;
using Sia.Shader.Compiler.Translation.IR.ControlFlow;
using Sia.Shader.Compiler.Translation.Valid;

namespace Sia.Shader.Compiler.Spirv;

internal sealed class SpirvTargetValidator : ShaderTargetValidator
{
    public static readonly SpirvTargetValidator Instance = new();

    protected override void ValidateTarget(Module module, ShaderTarget target)
        => target.ValidateForSpirv();

    protected override void ValidateInstruction(
        ControlFlowInstruction instruction,
        ShaderTarget target)
    {
        var spirv = target.Spirv;
        if (instruction.Operation is ValueOperation.Demote or ValueOperation.HelperInvocation)
            spirv.ValidateInvocationFeature("SPV_EXT_demote_to_helper_invocation", true, instruction.Span);
        if (instruction.Operation is ValueOperation.Builtin { AtomicMemory: { } atomic })
            spirv.ValidateMemoryOrder(atomic.Semantics | (atomic.UnequalSemantics ?? 0), instruction.Span);
        if (instruction.Operation is ValueOperation.Builtin { ImageAccess: { } image })
            spirv.ValidateImageVersion(image, instruction.Span);
        if (instruction.Operation is ValueOperation.Barrier { NativeMemory: { } barrier })
            spirv.ValidateMemoryOrder(barrier.Semantics, instruction.Span);
    }

    protected override void ValidateTerminator(
        ControlFlowTerminator terminator,
        ShaderTarget target)
    {
        if (terminator is ControlFlowTerminator.InvocationKill { ExplicitTermination: true } kill)
            target.Spirv.ValidateInvocationFeature("SPV_KHR_terminate_invocation", false, kill.Span);
    }

    protected override void ValidateExpression(Expression expression, ShaderTarget target)
    {
        if (expression is Expression.Call { ImageAccess: { } image })
            target.Spirv.ValidateImageVersion(image, expression.Span);
        if (expression is Expression.Call { AtomicMemory: { } atomic })
            target.Spirv.ValidateMemoryOrder(atomic.Semantics | (atomic.UnequalSemantics ?? 0), expression.Span);
        if (expression is Expression.HelperInvocation)
            target.Spirv.ValidateInvocationFeature("SPV_EXT_demote_to_helper_invocation", true, expression.Span);
    }

    protected override void ValidateStatement(Statement statement, ShaderTarget target)
    {
        var barrier = statement switch {
            Statement.Barrier control => control.NativeMemory,
            Statement.MemoryBarrier memory => memory.NativeMemory,
            _ => null
        };
        if (barrier is not null)
            target.Spirv.ValidateMemoryOrder(barrier.Semantics, statement.Span);
        if (statement is Statement.Kill)
            target.Spirv.ValidateInvocationFeature("SPV_EXT_demote_to_helper_invocation", true, statement.Span);
        if (statement is Statement.InvocationKill { ExplicitTermination: true })
            target.Spirv.ValidateInvocationFeature("SPV_KHR_terminate_invocation", false, statement.Span);
    }
}
