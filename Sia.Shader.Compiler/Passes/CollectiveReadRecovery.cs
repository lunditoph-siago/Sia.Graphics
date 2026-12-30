using Sia.Shader.Compiler.Translation.Analysis;
using Sia.Shader.Compiler.Translation.Front;
using Sia.Shader.Compiler.Translation.IR;
using Sia.Shader.Compiler.Translation.IR.ControlFlow;
using Sia.Shader.Compiler.Translation.Legalization;
using Sia.Shader.Compiler.Translation.Valid;

namespace Sia.Shader.Compiler.Translation.Proc;

internal static class CollectiveReadRecovery
{
    private sealed record Candidate(string Function, int Block, int Start, int Read, int End, int Value);
    private static bool Barrier(ControlFlowInstruction instruction) => instruction.Operation is ValueOperation.Barrier {
        Control: true, Workgroup: true, Storage: false, Texture: false, Subgroup: false,
        NativeMemory: { Scope: 2, Semantics: 264, ExecutionScope: 2 }
    };
    private static bool Read(ControlFlowInstruction instruction) => instruction.Operation is ValueOperation.Load {
        MemoryAccess: null, Pointer.Type: ShaderType.Pointer { Space: AddressSpace.Workgroup, Base: var type }
    } && instruction.Result is { } result && result.Type == type && CanonicalTypes.Data(type);

    public static IReadOnlyDictionary<string, ControlFlowFunction> Recover(Module module, IReadOnlyDictionary<string, ControlFlowFunction> graphs)
    {
        var effects = ShaderEffectAnalysis.Compute(module, graphs);
        var candidates = new Dictionary<(string Function, int Value), Candidate>();
        foreach (var graph in graphs.Values) foreach (var block in graph.Blocks) {
            for (var start = 0; start < block.Instructions.Count; start++) {
                if (!Barrier(block.Instructions[start])) continue;
                var read = -1;
                for (var end = start + 1; end < block.Instructions.Count; end++) {
                    var instruction = block.Instructions[end];
                    if (Barrier(instruction)) {
                        if (read >= 0) {
                            var value = block.Instructions[read].Result!.Value.Id;
                            candidates.Add((graph.Signature.Name, value), new(graph.Signature.Name, block.Id, start, read, end, value));
                            start = end;
                        }
                        break;
                    }
                    if (read < 0 && Read(instruction)) read = end;
                    else if (instruction.Effects != ShaderEffects.None) break;
                }
            }
        }
        if (candidates.Count == 0) return graphs;
        while (candidates.Count != 0) {
            var hypothesis = Rewrite(graphs, candidates.Values, false);
            foreach (var graph in hypothesis.Values) ControlFlowVerifier.Validate(graph, module, calleeEffects: effects);
            var divergent = new HashSet<(string Function, int Value)>();
            _ = UniformityAnalysis.AnalyzePreparedGraphs(module, hypothesis, divergent, privateInputCopies: true);
            var removed = false;
            foreach (var site in divergent) removed |= candidates.Remove(site);
            if (!removed) {
                var recovered = Rewrite(graphs, candidates.Values, true);
                foreach (var graph in recovered.Values) ControlFlowVerifier.Validate(graph, module, calleeEffects: effects);
                return recovered;
            }
        }
        return graphs;
    }

    public static CanonicalModule Run(CanonicalModule input)
    {
        ModuleValidator.Validate(input, native: true);
        var graphs = input.Functions.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        var deferred = input.DeferredFunctions.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        var effects = ShaderEffectAnalysis.Compute(input);
        var imported = new HashSet<string>(StringComparer.Ordinal);
        foreach (var function in input.Declarations.Functions.Where(f => deferred.ContainsKey(f.Name)))
            if (StructuredControlFlowReader.TryRead(function, input.Declarations, out var graph, out _, effects, native: true)) {
                ControlFlowAnalysis.RemoveUnreachable(graph!); graphs.Add(function.Name, graph!); imported.Add(function.Name);
            }
        var prepared = UniformityAnalysis.PrepareGraphs(input.Declarations, graphs);
        var recovered = Recover(input.Declarations, prepared).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        foreach (var name in imported) {
            if (ReferenceEquals(prepared[name], recovered[name])) recovered.Remove(name);
            else deferred.Remove(name);
        }
        var result = new CanonicalModule(input.Declarations, recovered, deferred, input.EntryFunctions);
        ModuleValidator.Validate(result, native: true); return result;
    }

    private static IReadOnlyDictionary<string, ControlFlowFunction> Rewrite(IReadOnlyDictionary<string, ControlFlowFunction> graphs,
        IEnumerable<Candidate> candidates, bool removeBarriers)
    {
        var output = graphs.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        foreach (var group in candidates.GroupBy(c => c.Function)) {
            var graph = graphs[group.Key].Copy();
            foreach (var block in graph.Blocks) {
                var selected = group.Where(c => c.Block == block.Id).ToArray();
                if (selected.Length == 0) continue;
                var reads = selected.ToDictionary(c => c.Read);
                var barriers = selected.SelectMany(c => new[] { c.Start, c.End }).ToHashSet();
                var instructions = block.Instructions.ToArray(); block.Instructions.Clear();
                for (var i = 0; i < instructions.Length; i++) {
                    if (removeBarriers && barriers.Contains(i)) continue;
                    var instruction = instructions[i];
                    if (reads.ContainsKey(i)) {
                        var load = (ValueOperation.Load)instruction.Operation;
                        instruction = instruction with { Operation = new ValueOperation.Builtin("workgroupUniformLoad", [load.Pointer], instruction.Result!.Value.Type) };
                    }
                    block.Instructions.Add(instruction);
                }
            }
            output[group.Key] = graph;
        }
        return output;
    }
}
