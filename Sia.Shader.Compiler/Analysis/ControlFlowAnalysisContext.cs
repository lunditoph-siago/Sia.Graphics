using System.Collections.Frozen;
using Sia.Shader.Compiler.Translation.IR.ControlFlow;

namespace Sia.Shader.Compiler.Translation.Analysis;

[Flags]
internal enum ControlFlowAnalyses { None = 0, Predecessors = 1, Dominance = 2, All = Predecessors | Dominance }

internal sealed class ControlFlowAnalysisContext(ControlFlowFunction function)
{
    private IReadOnlyDictionary<int, IReadOnlyList<(ControlFlowBlock Block, ControlFlowEdge Edge)>>? _predecessors;
    private IReadOnlyDictionary<int, IReadOnlySet<int>>? _dominance;

    internal void RequireFunction(ControlFlowFunction candidate)
    {
        if (!ReferenceEquals(function, candidate)) throw new ArgumentException("Analysis context belongs to another function.", nameof(candidate));
    }

    internal IReadOnlyDictionary<int, IReadOnlyList<(ControlFlowBlock Block, ControlFlowEdge Edge)>> Predecessors
        => _predecessors ??= ControlFlowAnalysis.Predecessors(function).ToFrozenDictionary(p => p.Key,
            p => (IReadOnlyList<(ControlFlowBlock Block, ControlFlowEdge Edge)>)p.Value.AsReadOnly());

    internal IReadOnlyDictionary<int, IReadOnlySet<int>> Dominance
        => _dominance ??= ControlFlowAnalysis.Dominators(function, Predecessors).ToFrozenDictionary(p => p.Key,
            p => (IReadOnlySet<int>)p.Value.ToFrozenSet());

    internal void Preserve(ControlFlowAnalyses preserved)
    {
        if ((preserved & ControlFlowAnalyses.Predecessors) == 0) _predecessors = null;
        if ((preserved & ControlFlowAnalyses.Dominance) == 0) _dominance = null;
    }
}
