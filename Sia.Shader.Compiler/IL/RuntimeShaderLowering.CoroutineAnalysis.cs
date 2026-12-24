using System.Reflection.Emit;
using Sia.Shader.Compiler.Metadata;
using Sia.Shader.Compiler.Model;

namespace Sia.Shader.Compiler.IL;

internal sealed partial class RuntimeShaderLowering
{
    private sealed record Continuation(int Entry, HashSet<int> Targets, HashSet<int> Writes, bool CanReturn);

    private sealed record CoroutinePlan(
        CilControlFlowGraph Graph,
        Dictionary<int, int> Resumes,
        HashSet<int>[] Live,
        Continuation[] Stages,
        bool Dynamic,
        bool CanBatch,
        bool NeedsToken)
    {
        private readonly Dictionary<int, uint> _tokens = Stages.Select((stage, i) => (stage.Entry, Token: (uint)i))
            .ToDictionary(static s => s.Entry, static s => s.Token);

        public Dictionary<int, uint> InvocationAxes { get; } = [];

        public uint Token(int entry) => _tokens[entry];
    }

    private static CoroutinePlan SplitCoroutine(ShaderKernel kernel, CilCallResolver calls)
    {
        var instructions = new List<CilInstruction>();
        var resumes = new Dictionary<int, int>();
        foreach (var block in kernel.ControlFlowGraph.Blocks) {
            for (var index = 0; index < block.Instructions.Count; index++) {
                var instruction = block.Instructions[index];
                if (instruction.OpCode == OpCodes.Call &&
                    calls.Resolve(instruction.Operand.GetInt32(instruction.Offset)) is { Intrinsic: IntrinsicKind.SuspendAsync } call) {
                    ValidateAwait(block, index, call, calls);
                    var end = block.Instructions[++index].EndOffset;
                    resumes.Add(instruction.Offset, end);
                    instruction = new(instruction.Offset, OpCodes.Ret, CilOperand.None.Instance, end - instruction.Offset);
                }
                instructions.Add(instruction);
            }
        }
        if (resumes.Count == 0)
            throw Error(0, "A coroutine requires at least one direct await of Gpu.SuspendAsync().");

        var graph = CilControlFlowGraph.Create(instructions, instructions[^1].EndOffset);
        var blocks = graph.Blocks;
        var offsets = blocks.ToDictionary(static b => b.StartOffset, static b => b.Id);
        foreach (var (offset, start) in resumes) {
            if (!offsets.TryGetValue(start, out var entry))
                throw Error(offset, "A suspension requires a continuation.");
            resumes[offset] = entry;
        }

        var writes = blocks.Select(static _ => new HashSet<int>()).ToArray();
        var live = AnalyzeLiveness(graph, resumes, writes, kernel);
        var scopes = new Dictionary<int, Continuation>();
        var pending = new Queue<int>();
        pending.Enqueue(0);
        while (pending.TryDequeue(out var entry)) {
            if (scopes.ContainsKey(entry)) continue;
            var targets = new HashSet<int>();
            var modified = new HashSet<int>();
            var canReturn = false;
            var seen = new HashSet<int>();
            var stack = new Stack<int>();
            stack.Push(entry);
            while (stack.TryPop(out var id)) {
                if (!seen.Add(id)) continue;
                modified.UnionWith(writes[id]);
                var block = blocks[id];
                var last = block.Instructions[^1];
                if (resumes.TryGetValue(last.Offset, out var next)) {
                    if (targets.Add(next)) pending.Enqueue(next);
                }
                else if (last.OpCode == OpCodes.Ret) canReturn = true;
                else {
                    foreach (var successor in block.Successors) stack.Push(successor);
                }
            }
            scopes.Add(entry, new(entry, targets, modified, canReturn));
        }
        if (scopes.Count == 1) throw Error(0, "No reachable suspension.");

        var indegree = scopes.Keys.ToDictionary(static id => id, static _ => 0);
        foreach (var scope in scopes.Values)
            foreach (var target in scope.Targets) indegree[target]++;
        var order = new List<Continuation>();
        pending.Enqueue(0);
        while (pending.TryDequeue(out var entry)) {
            order.Add(scopes[entry]);
            foreach (var next in scopes[entry].Targets)
                if (--indegree[next] == 0) pending.Enqueue(next);
        }
        var cyclic = order.Count != scopes.Count;
        if (cyclic) order.AddRange(scopes.Values.Where(s => indegree[s.Entry] != 0));
        var dynamic = cyclic || order.Any(s => s.Targets.Count > 1 || s.CanReturn && s.Targets.Count != 0);
        var token = dynamic || order.Any(s => s.Targets.Count == 1 && !live[s.Targets.Single()].Overlaps(s.Writes));
        var canBatch = cyclic && order.Count <= 3 && !WritesBeforeSuspension(graph, resumes);
        return new(graph, resumes, live, order.ToArray(), dynamic, canBatch, token);
    }

    private static uint RematerializeInvocationAxes(CoroutinePlan plan, CilCallResolver calls)
    {
        var graph = plan.Graph;
        var axes = plan.InvocationAxes;
        var entry = graph.Blocks[0].Instructions;
        for (var i = 0; i + 4 < entry.Count; i++) {
            var id = entry[i];
            var slot = entry[i + 1];
            var receiver = entry[i + 2];
            var component = entry[i + 3];
            var store = entry[i + 4];
            if (id.OpCode != OpCodes.Call || !slot.OpCode.Name!.StartsWith("stloc", StringComparison.Ordinal) ||
                (receiver.OpCode != OpCodes.Ldloca && receiver.OpCode != OpCodes.Ldloca_S) ||
                slot.VariableIndex != receiver.VariableIndex || component.OpCode != OpCodes.Call ||
                !store.OpCode.Name!.StartsWith("stloc", StringComparison.Ordinal) ||
                calls.Resolve(id.Operand.GetInt32(id.Offset))?.Intrinsic != IntrinsicKind.GlobalInvocationId ||
                calls.Resolve(component.Operand.GetInt32(component.Offset)) is not {
                    DeclaringType: MetadataNames.k_UInt3Name, Name: "get_X" or "get_Y" or "get_Z"
                } getter) continue;
            if (plan.Stages.Skip(1).Any(s => plan.Live[s.Entry].Contains(store.VariableIndex)))
                axes[store.VariableIndex] = getter.Name switch { "get_X" => 0u, "get_Y" => 1u, _ => 2u };
        }
        if (axes.Count != 0) {
            var writes = graph.Blocks.SelectMany(static b => b.Instructions).Where(static op =>
                    op.OpCode.Name!.StartsWith("stloc", StringComparison.Ordinal) ||
                    op.OpCode == OpCodes.Ldloca || op.OpCode == OpCodes.Ldloca_S);
            foreach (var (index, count) in writes.CountBy(static op => op.VariableIndex))
                if (count != 1) axes.Remove(index);
            foreach (var scope in plan.Stages) plan.Live[scope.Entry].ExceptWith(axes.Keys);
        }
        return (uint)axes.Count;
    }

    private static bool IsAcyclic(CilControlFlowGraph graph)
    {
        var indegree = new int[graph.Blocks.Count];
        foreach (var block in graph.Blocks)
            foreach (var target in block.Successors) indegree[target]++;
        var queue = new Queue<int>(graph.Blocks.Where(b => indegree[b.Id] == 0).Select(static b => b.Id));
        while (queue.TryDequeue(out var id))
            foreach (var target in graph.Blocks[id].Successors)
                if (--indegree[target] == 0) queue.Enqueue(target);
        return indegree.All(static n => n == 0);
    }

    private static bool WritesBeforeSuspension(CilControlFlowGraph graph, Dictionary<int, int> resumes)
    {
        var pending = new Stack<int>(graph.Blocks.Where(b => b.Instructions.Any(op =>
            op.OpCode.Name!.StartsWith("stind", StringComparison.Ordinal) ||
            op.OpCode == OpCodes.Stobj || op.OpCode == OpCodes.Stfld)).Select(b => b.Id));
        var visited = new HashSet<int>();
        while (pending.TryPop(out var id)) {
            if (!visited.Add(id)) continue;
            var block = graph.Blocks[id];
            if (resumes.ContainsKey(block.Instructions[^1].Offset)) return true;
            foreach (var successor in block.Successors) pending.Push(successor);
        }
        return false;
    }

    private static HashSet<int>[] AnalyzeLiveness(CilControlFlowGraph graph, Dictionary<int, int> resumes,
        HashSet<int>[] writes, ShaderKernel kernel)
    {
        var blocks = graph.Blocks;
        var live = blocks.Select(static _ => new HashSet<int>()).ToArray();
        var kills = blocks.Select(static _ => new HashSet<int>()).ToArray();
        var predecessors = blocks.Select(static _ => new List<int>()).ToArray();
        var mutableArguments = new HashSet<int>();
        foreach (var block in blocks) {
            var id = block.Id;
            foreach (var successor in block.Successors) predecessors[successor].Add(id);
            if (resumes.TryGetValue(block.Instructions[^1].Offset, out var next)) predecessors[next].Add(id);
            foreach (var op in block.Instructions) {
                var name = op.OpCode.Name!;
                var local = name.StartsWith("ldloc", StringComparison.Ordinal) || name.StartsWith("stloc", StringComparison.Ordinal);
                if (!local && !name.StartsWith("ldarg", StringComparison.Ordinal) && !name.StartsWith("starg", StringComparison.Ordinal))
                    continue;
                var index = op.VariableIndex;
                if (!local && kernel.Parameters[index].Kind != KernelParameterKind.PushConstant) continue;
                var variable = local ? index : ~index;
                var store = name.StartsWith("st", StringComparison.Ordinal);
                if (store || op.OpCode == OpCodes.Ldloca || op.OpCode == OpCodes.Ldloca_S ||
                    op.OpCode == OpCodes.Ldarga || op.OpCode == OpCodes.Ldarga_S) {
                    writes[id].Add(variable);
                    if (!local) mutableArguments.Add(variable);
                }
                if (store) kills[id].Add(variable);
                else if (!kills[id].Contains(variable)) live[id].Add(variable);
            }
        }

        var work = new Queue<int>(blocks.Reverse().Select(static b => b.Id));
        while (work.TryDequeue(out var id)) {
            foreach (var pred in predecessors[id]) {
                var changed = false;
                foreach (var variable in live[id])
                    if (!kills[pred].Contains(variable)) changed |= live[pred].Add(variable);
                if (changed) work.Enqueue(pred);
            }
        }
        foreach (var set in live)
            set.RemoveWhere(v => v < 0 && !mutableArguments.Contains(v));
        return live;
    }
}
