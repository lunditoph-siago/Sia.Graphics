using Sia.Shader.Compiler.Translation.Analysis;
using Sia.Shader.Compiler.Translation.IR;
using Sia.Shader.Compiler.Translation.IR.ControlFlow;

namespace Sia.Shader.Compiler.Translation.Proc;

internal static class StructurePromotion
{
    private static bool Local(ShaderType type) => type is ShaderType.Structure { IsLocal: true };

    internal static IReadOnlySet<string>? Helpers(CanonicalModule module)
        => !module.Declarations.Structures.Any(Local) ? null : module.Declarations.Functions
            .Where(f => f.Stage is null && (Local(f.ReturnType) || f.Arguments.Any(a => Local(a.Type))))
            .Select(f => f.Name).ToHashSet(StringComparer.Ordinal);

    internal static void Run(CanonicalModule module)
    {
        if (!module.Declarations.Structures.Any(Local)) return;
        foreach (var graph in module.Functions.Values) {
            if (!UsesLocal(graph)) continue;

            AggregateReadPromotion.Run(graph);
            LocalValuePromotion.Run(graph);
            SplitParameters(graph);
            FoldProjections(graph);
            DeadValueElimination.Run(graph);
        }
        // A structure whose address escaped may still be needed by another
        // local structure. Only drop the declarations when all values are gone.
        if (module.DeferredFunctions.Count == 0 && !module.Functions.Values.Any(UsesLocal))
            module.Declarations.Structures.RemoveAll(t => t.IsLocal);
    }

    private static bool UsesLocal(ControlFlowFunction graph)
    {
        static bool Contains(ShaderType? type) => type switch {
            ShaderType.Structure s => s.IsLocal,
            ShaderType.Pointer p => Contains(p.Base),
            ShaderType.Array a => Contains(a.Element),
            _ => false
        };
        return Contains(graph.Signature.ReturnType) || graph.Signature.Arguments.Any(a => Contains(a.Type))
            || graph.Blocks.Any(b => b.Parameters.Any(p => Contains(p.Type)) || b.Instructions.Any(i => Contains(i.Result?.Type)));
    }

    // Merge fields independently, including at loop backedges. Rebuilding the
    // original value keeps whole-structure consumers valid until dead code removal.
    private static void SplitParameters(ControlFlowFunction graph)
    {
        var predecessors = ControlFlowAnalysis.Predecessors(graph);
        foreach (var block in graph.Blocks) {
            for (var i = 0; i < block.Parameters.Count;) {
                var parameter = block.Parameters[i];
                if (parameter.Type is not ShaderType.Structure { IsLocal: true } type) {
                    i++;
                    continue;
                }
                var incoming = predecessors[block.Id];
                block.Parameters.RemoveAt(i);
                if (incoming.Count == 1) {
                    var arguments = incoming[0].Edge.Arguments;
                    block.Instructions.Insert(0, new(parameter, new ValueOperation.Let("sia_result", arguments[i])));
                    arguments.RemoveAt(i);
                    continue;
                }
                var fields = type.Members.Select(m => graph.Value(m.Type)).ToArray();
                block.Parameters.InsertRange(i, fields);
                block.Instructions.Insert(0, new(parameter, new ValueOperation.Construct(fields)));
                foreach (var (source, edge) in incoming.Distinct()) {
                    var value = edge.Arguments[i];
                    edge.Arguments.RemoveAt(i);
                    var index = i;
                    foreach (var member in type.Members) {
                        var field = graph.Value(member.Type);
                        source.Instructions.Add(new(field, new ValueOperation.Member(value, member.Name)));
                        edge.Arguments.Insert(index++, field);
                    }
                }
            }
        }
    }

    // Only redirect a projection to its already evaluated SSA input. Never
    // duplicate loads or replay expression trees at the point of use.
    private static void FoldProjections(ControlFlowFunction graph)
    {
        var definitions = graph.Blocks.SelectMany(b => b.Instructions).Where(i => i.Result is not null)
            .ToDictionary(i => i.Result!.Value.Id, i => i.Operation);
        var vectors = new HashSet<int>();
        ValueOperation? Source(SsaValue value)
        {
            while (definitions.GetValueOrDefault(value.Id) is ValueOperation.Let alias) value = alias.Value;
            return definitions.GetValueOrDefault(value.Id);
        }
        ValueOperation? Project(ValueOperation operation, SsaValue result)
        {
            if (operation is ValueOperation.Member member && member.Base.Type is ShaderType.Structure { IsLocal: true } type
                && Source(member.Base) is ValueOperation.Construct ctor) {
                if (ctor.Components.Count == 0) return new ValueOperation.Construct([]);
                var index = 0;
                while (type.Members[index].Name != member.Name) index++;
                if (result.Type is ShaderType.Vector) vectors.Add(result.Id);
                return new ValueOperation.Let("sia_field", ctor.Components[index]);
            }
            if (operation is ValueOperation.Access lane && lane.Base.Type is ShaderType.Vector vector
                && Source(lane.Index) is ValueOperation.Literal { Value: uint component } && component < vector.Size) {
                var value = lane.Base;
                while (!vectors.Contains(value.Id) && definitions.GetValueOrDefault(value.Id) is ValueOperation.Let alias)
                    value = alias.Value;
                if (vectors.Contains(value.Id) && Source(value) is ValueOperation.Construct parts
                    && parts.Components.Count == vector.Size && parts.Components[(int)component].Type == result.Type)
                    return new ValueOperation.Let("sia_lane", parts.Components[(int)component]);
            }
            return null;
        }
        bool changed;
        do {
            changed = false;
            foreach (var block in graph.Blocks) {
                for (var i = 0; i < block.Instructions.Count; i++) {
                    var instruction = block.Instructions[i];
                    if (instruction.Result is not { } result || Project(instruction.Operation, result) is not { } field) continue;
                    block.Instructions[i] = instruction with { Operation = field };
                    definitions[result.Id] = field;
                    changed = true;
                }
            }
        } while (changed);
    }
}
