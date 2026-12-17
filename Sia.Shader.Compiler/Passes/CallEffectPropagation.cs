using Sia.Shader.Compiler.Translation.Analysis;
using Sia.Shader.Compiler.Translation.IR.ControlFlow;

namespace Sia.Shader.Compiler.Translation.Proc;

internal static class CallEffectPropagation
{
    internal static void Run(CanonicalModule module, ICollection<CanonicalPassTrace>? traces = null)
    {
        var effects = ShaderEffectAnalysis.Compute(module);
        foreach (var graph in module.Functions.Values) {
            string? before = traces is null ? null : ControlFlowPrinter.Write(graph);
            foreach (var block in graph.Blocks)
                for (int i = 0; i < block.Instructions.Count; i++)
                    if (block.Instructions[i].Operation is ValueOperation.Call call
                        && effects.TryGetValue(call.Function, out var callee) && (call.CalleeEffects & callee) != callee)
                        block.Instructions[i] = block.Instructions[i] with { Operation = call with { CalleeEffects = call.CalleeEffects | callee } };
            traces?.Add(new(graph.Signature.Name, "canonical-call-effects", before!, ControlFlowPrinter.Write(graph),
                "CFG topology, predecessor edges, dominance, argument evaluation order", "call requirement summaries") {
                Preserved = ControlFlowAnalyses.All
            });
        }
    }
}
