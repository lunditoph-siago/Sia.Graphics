namespace Sia.Shader.Compiler.Spirv;

public static partial class SpirvReader
{
    private sealed partial class PointerPhiLowering
    {
        private sealed record PointerReturn(Node Node, uint Type);
        private readonly Dictionary<uint, PointerReturn> _returns = [];
        private readonly Dictionary<SpirvInstruction, uint> _returnOwners = [];
        private IEnumerable<uint> ReturnSources(SpirvInstruction function) => _returnOwners
            .Where(p => p.Value == function.Operands[1]).Select(p => p.Key.Operands[0]);
        private static IEnumerable<(Shape Shape, int Position)> ReturnFields(Node node)
        {
            foreach (var shape in node.Shapes.Values.OrderBy(s => s.Tag))
                for (var p = 0; p < shape.Parts.Length; p++)
                    if (shape.Parts[p].Constant == 0) yield return (shape, p);
        }
        private void PrepareReturns()
        {
            foreach (var node in _nodes.Values.Where(n => (Op)n.Instruction.Opcode == Op.Function)) {
                var type = FindType(Op.TypeStruct, [_uintType, .. ReturnFields(node).Select(p => p.Shape.Parts[p.Position].Type)]);
                _returns.Add(node.Instruction.Operands[1], new(node, type));
            }
        }
        private bool RewriteReturnInstruction(SpirvInstruction instruction, List<SpirvInstruction> output)
        {
            if (!_returnOwners.TryGetValue(instruction, out var owner) || !_returns.TryGetValue(owner, out var result)) return false;
            var value = _nodes[instruction.Operands[0]]; var constructed = Id();
            Add(output, instruction, Op.CompositeConstruct, [result.Type, constructed, value.Selector,
                .. ReturnFields(result.Node).Select(p => Slot(value, p.Shape, p.Position))]);
            Add(output, instruction, Op.ReturnValue, constructed); return true;
        }
    }
}
