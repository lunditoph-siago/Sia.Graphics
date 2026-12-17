using System.Reflection.Metadata;

namespace Sia.Shader.Compiler.IL;

public sealed class ShaderCilView
{
    private readonly HashSet<int> _reachableBlockIds;

    public ShaderCilView(CilControlFlowGraph graph, CilCallResolver resolver)
    {
        Graph = graph;
        Resolver = resolver;
        _reachableBlockIds = ComputeReachableBlockIds(graph);
    }

    public static ShaderCilView Decode(
        MetadataReader reader,
        MethodDefinitionHandle method,
        ReadOnlySpan<byte> il,
        CilCallResolver resolver)
    {
        var graph = CilControlFlowGraph.Create(CilInstructionDecoder.Decode(il), il.Length);
        var view = new ShaderCilView(graph, resolver);
        new CilStackAnalyzer(reader, method).Validate(view);
        return view;
    }

    public CilControlFlowGraph Graph { get; }

    public CilCallResolver Resolver { get; }

    public IEnumerable<CilBasicBlock> ReachableBlocks =>
        Graph.Blocks.Where(block => _reachableBlockIds.Contains(block.Id));

    public bool IsReachable(CilBasicBlock block) => _reachableBlockIds.Contains(block.Id);

    public ResolvedCall ResolveCall(CilBasicBlock block, int instructionIndex)
    {
        var instruction = block.Instructions[instructionIndex];
        return Resolver.Resolve(instruction.Operand.GetInt32(instruction.Offset));
    }

    private static HashSet<int> ComputeReachableBlockIds(CilControlFlowGraph graph)
    {
        var reachable = new HashSet<int>();
        if (graph.Blocks.Count == 0) {
            return reachable;
        }

        var pending = new Queue<int>();
        reachable.Add(0);
        pending.Enqueue(0);
        while (pending.TryDequeue(out var blockId)) {
            foreach (var successor in graph.Blocks[blockId].Successors) {
                if (reachable.Add(successor)) {
                    pending.Enqueue(successor);
                }
            }
        }

        return reachable;
    }
}
