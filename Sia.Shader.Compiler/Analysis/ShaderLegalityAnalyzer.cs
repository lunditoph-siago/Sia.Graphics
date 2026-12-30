using System.Reflection.Emit;
using Sia.Shader.Compiler.Diagnostics;
using Sia.Shader.Compiler.IL;
using Sia.Shader.Compiler.Metadata;

namespace Sia.Shader.Compiler.Analysis;

internal static class ShaderLegalityAnalyzer
{
    public static void Analyze(
        string method,
        ShaderCilView view,
        ICollection<CompilationDiagnostic> diagnostics,
        string? stageOutputType = null)
    {
        foreach (var block in view.Graph.Blocks) {
            for (var index = 0; index < block.Instructions.Count; index++) {
                var instruction = block.Instructions[index];
                if (instruction.OpCode == OpCodes.Newarr || instruction.OpCode == OpCodes.Box) {
                    Add(
                        diagnostics,
                        CompilationDiagnosticIds.ManagedHeapAllocation,
                        "Managed heap allocation is not supported inside a shader.",
                        method,
                        instruction.Offset);
                }
                else if (instruction.OpCode == OpCodes.Newobj &&
                      !IsRecognizedValueTypeConstructor(
                          view, block, index, stageOutputType)) {
                    Add(
                        diagnostics,
                        CompilationDiagnosticIds.ManagedHeapAllocation,
                        "Managed heap allocation is not supported inside a shader.",
                        method,
                        instruction.Offset);
                }
                else if (instruction.OpCode is var exceptionOpCode &&
                      (exceptionOpCode == OpCodes.Throw ||
                       exceptionOpCode == OpCodes.Rethrow ||
                       exceptionOpCode == OpCodes.Leave ||
                       exceptionOpCode == OpCodes.Leave_S ||
                       exceptionOpCode == OpCodes.Endfinally ||
                       exceptionOpCode == OpCodes.Endfilter)) {
                    Add(
                        diagnostics,
                        CompilationDiagnosticIds.ExceptionHandling,
                        "Exception handling is not supported inside a shader.",
                        method,
                        instruction.Offset);
                }
                else if (instruction.OpCode == OpCodes.Callvirt &&
                      !IsProvablyNonVirtualCall(view, block, index)) {
                    Add(
                        diagnostics,
                        CompilationDiagnosticIds.DynamicDispatch,
                        "Virtual and interface dispatch are not supported inside a shader.",
                        method,
                        instruction.Offset);
                }
                else if (instruction.OpCode == OpCodes.Ldstr) {
                    Add(
                        diagnostics,
                        CompilationDiagnosticIds.UnsupportedManagedValue,
                        "Managed strings are not supported inside a shader.",
                        method,
                        instruction.Offset);
                }
            }
        }
    }

    private static bool IsProvablyNonVirtualCall(ShaderCilView view, CilBasicBlock block, int index)
    {
        var call = view.ResolveCall(block, index);
        return call.Intrinsic is not null || call.DeclaringType == MetadataNames.k_UInt3Name;
    }

    private static bool IsRecognizedValueTypeConstructor(
        ShaderCilView view,
        CilBasicBlock block,
        int index,
        string? stageOutputType)
    {
        var call = view.ResolveCall(block, index);
        return call.Intrinsic == IntrinsicKind.MathConstruct ||
            call.DeclaringType == stageOutputType || view.Resolver.IsValueConstructor(call);
    }

    private static void Add(
        ICollection<CompilationDiagnostic> diagnostics,
        string id,
        string message,
        string method,
        int offset) =>
        diagnostics.Add(new CompilationDiagnostic(
            id,
            CompilationDiagnosticSeverity.Error,
            message,
            method,
            offset));
}
