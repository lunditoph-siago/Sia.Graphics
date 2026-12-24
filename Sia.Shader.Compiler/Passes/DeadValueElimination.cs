using Sia.Shader.Compiler.Translation.Analysis;
using Sia.Shader.Compiler.Translation.IR;
using Sia.Shader.Compiler.Translation.IR.ControlFlow;

namespace Sia.Shader.Compiler.Translation.Proc;

public static class DeadValueElimination
{
    public static void Run(ControlFlowFunction graph) => Run(graph, null);

    internal static void Run(ControlFlowFunction graph, ControlFlowAnalysisContext? analyses)
    {
        analyses?.RequireFunction(graph);
        var predecessors = (analyses ?? new ControlFlowAnalysisContext(graph)).Predecessors;
        var definitions = graph.Blocks.SelectMany(b => b.Instructions).Where(i => i.Result is not null).ToDictionary(i => i.Result!.Value.Id);
        var parameters = graph.Blocks.SelectMany(b => b.Parameters.Select((p, index) => (p.Id, Values: predecessors[b.Id].Select(e => e.Edge.Arguments[index]).ToArray())))
            .ToDictionary(p => p.Id, p => p.Values);
        var live = new HashSet<int>(); var pending = new Stack<SsaValue>();
        foreach (var block in graph.Blocks) {
            foreach (var value in block.Terminator!.Operands) pending.Push(value);
            foreach (var instruction in block.Instructions)
                if (instruction.Effects != ShaderEffects.None || instruction.Result is null) {
                    if (instruction.Result is { } result) pending.Push(result);
                    foreach (var operand in instruction.Operation.Operands) pending.Push(operand);
                }
        }
        while (pending.TryPop(out var value)) {
            if (!live.Add(value.Id)) continue;
            if (definitions.TryGetValue(value.Id, out var definition))
                foreach (var operand in definition.Operation.Operands) pending.Push(operand);
            else if (parameters.TryGetValue(value.Id, out var incoming))
                foreach (var operand in incoming) pending.Push(operand);
        }
        foreach (var block in graph.Blocks) {
            block.Instructions.RemoveAll(i => i.Result is { } value
                && i.Effects == ShaderEffects.None && !live.Contains(value.Id));
            for (var p = block.Parameters.Count - 1; p >= 0; p--)
                if (!live.Contains(block.Parameters[p].Id)) {
                    block.Parameters.RemoveAt(p);
                    foreach (var edge in predecessors[block.Id].Select(p => p.Edge).Distinct()) edge.Arguments.RemoveAt(p);
                }
        }
        analyses?.Preserve(ControlFlowAnalyses.All);
    }
}
