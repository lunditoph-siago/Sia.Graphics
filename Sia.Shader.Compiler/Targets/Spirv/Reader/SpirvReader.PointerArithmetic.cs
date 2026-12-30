namespace Sia.Shader.Compiler.Spirv;

public static partial class SpirvReader
{
    private sealed partial class PointerPhiLowering
    {
        private readonly List<SpirvInstruction> _addedPointerDecorations = [];
        private bool ZeroElement(uint id) => _definitions.TryGetValue(id, out var value)
            && (Op)value.Opcode == Op.Constant && value.Operands.Skip(2).All(word => word == 0);
        private uint PathParent(Shape shape, SpirvInstruction anchor)
        {
            if (shape.Root == 0) throw Error("Pointer arithmetic based on null requires separate address semantics.", anchor);
            var type = _types[_definitions[shape.Root].Operands[0]].Operands[2];
            for (var p = 0; p < shape.Parts.Length - 1; p++) {
                var t = _types[type];
                type = (Op)t.Opcode == Op.TypeStruct
                    ? t.Operands[1 + (int)_definitions[shape.Parts[p].Constant].Operands[2]] : t.Operands[1];
            }
            return type;
        }
        private bool ArrayElement(Shape shape, SpirvInstruction anchor) => shape.Parts.Length != 0
            && (Op)_types[PathParent(shape, anchor)].Opcode is Op.TypeArray or Op.TypeRuntimeArray;
        private void ValidateArithmetic(SpirvInstruction instruction)
        {
            var a = instruction.Operands;
            IndexPart(a[3]);
            var baseType = _nodes[a[2]].Instruction.Operands[0];
            if (_types[baseType].Operands[1] != _types[a[0]].Operands[1]) throw Error("Pointer arithmetic storage class mismatch.", instruction);
            if (_types[baseType].Operands[1] == 12 && !binary.Instructions.Any(i => (Op)i.Opcode == Op.Decorate
                && i.Operands is [var target, 6, > 0] && target == baseType))
                throw Error("Storage pointer arithmetic requires an ArrayStride on its base pointer type.", instruction);
            ValidateAccess(instruction with { Operands = [a[0], a[1], a[2], .. a[4..]] });
        }
        private Shape ArithmeticShape(Shape source, SpirvInstruction instruction)
        {
            var a = instruction.Operands;
            if (!ArrayElement(source, instruction)) {
                if (!ZeroElement(a[3])) throw Error("Pointer arithmetic requires a finite innermost-array element provenance.", instruction);
                return ShapeFor(source.Root, [.. source.Parts, .. a[4..].Select(IndexPart)]);
            }
            var width = Math.Max(32, Math.Max(_types[IndexType(source, source.Parts.Length - 1)].Operands[1], _types[_definitions[a[3]].Operands[0]].Operands[1]));
            var type = FindType(Op.TypeInt, [width, 0]);
            return ShapeFor(source.Root, [.. source.Parts[..^1], new Part(0, type), .. a[4..].Select(IndexPart)]);
        }
        private uint SignedElement(uint id, uint type, SpirvInstruction anchor, List<SpirvInstruction> output)
        {
            uint source = _definitions[id].Operands[0], width = _types[type].Operands[1];
            if (_types[source].Operands[1] != width) {
                var signed = FindType(Op.TypeInt, [width, 1]);
                id = CompareValue(output, anchor, Op.SConvert, signed, id); source = signed;
            }
            return source == type ? id : CompareValue(output, anchor, Op.Bitcast, type, id);
        }
        private void ArithmeticShadows(Node node, List<SpirvInstruction> output)
        {
            var i = node.Instruction; var a = i.Operands; var source = _nodes[a[2]];
            var pairs = source.Shapes.Values.Select(s => (Source: s, Target: ArithmeticShape(s, i))).ToArray();
            var selector = Literal(_uintType, pairs[0].Target.Tag);
            foreach (var pair in pairs.Skip(1)) {
                var condition = CompareValue(output, i, Op.IEqual, _boolType, source.Selector, Literal(_uintType, pair.Source.Tag));
                selector = CompareValue(output, i, Op.Select, _uintType, condition, Literal(_uintType, pair.Target.Tag), selector);
            }
            Add(output, i, Op.CopyObject, _uintType, node.Selector, selector);
            foreach (var target in node.Shapes.Values)
                for (var p = 0; p < target.Parts.Length; p++) if (target.Parts[p].Constant == 0) {
                    uint type = target.Parts[p].Type, selected = Literal(type, 0);
                    foreach (var pair in pairs.Where(pair => pair.Target.Key == target.Key)) {
                        var parent = pair.Source; uint value;
                        if (ArrayElement(parent, i) && p == parent.Parts.Length - 1)
                            value = CompareValue(output, i, Op.IAdd, type, IndexAs(source, parent, p, type, output, i), SignedElement(a[3], type, i, output));
                        else value = p < parent.Parts.Length ? IndexValue(source, parent, p) : a[4 + p - parent.Parts.Length];
                        var condition = CompareValue(output, i, Op.IEqual, _boolType, source.Selector, Literal(_uintType, parent.Tag));
                        selected = CompareValue(output, i, Op.Select, type, condition, value, selected);
                    }
                    Add(output, i, Op.CopyObject, type, Slot(node, target, p), selected);
                }
        }
        private bool MaterializeArithmetic(Node node, Shape shape, uint pointer, List<SpirvInstruction> output)
        {
            var i = node.Instruction; var a = i.Operands;
            if (!ArrayElement(shape, i)) return false;
            uint parent = PathParent(shape, i), space = _types[a[0]].Operands[1];
            if (space == 12) {
                var stride = binary.Instructions.FirstOrDefault(x => (Op)x.Opcode == Op.Decorate && x.Operands is [var target, 6, > 0] && target == parent);
                if (stride is null) throw Error("Pointer arithmetic array requires an explicit ArrayStride.", i);
                var existing = binary.Instructions.Concat(_addedPointerDecorations).FirstOrDefault(x => (Op)x.Opcode == Op.Decorate && x.Operands is [var target, 6, _] && target == a[0]);
                if (existing is null) _addedPointerDecorations.Add(new((ushort)Op.Decorate, [a[0], 6, stride.Operands[2]]));
                else if (existing.Operands[2] != stride.Operands[2]) throw Error("Pointer arithmetic result stride does not match its array.", i);
            }
            var last = shape.Parts.Length - 1; uint type = IndexType(shape, last), index = IndexValue(node, shape, last);
            var active = CompareValue(output, i, Op.IEqual, _boolType, node.Selector, Literal(_uintType, shape.Tag));
            index = CompareValue(output, i, Op.Select, type, active, index, Literal(type, 0));
            var zero = CompareValue(output, i, Op.IEqual, _boolType, index, Literal(type, 0));
            var previous = CompareValue(output, i, Op.ISub, type, index, Literal(type, 1));
            var baseIndex = CompareValue(output, i, Op.Select, type, zero, Literal(type, 0), previous);
            uint element = CompareValue(output, i, Op.Select, type, zero, Literal(type, 0), Literal(type, 1)), address = Id();
            Add(output, i, Op.AccessChain, [a[0], address, shape.Root, .. shape.Parts[..^1].Select((part, p) => part.Constant != 0 ? part.Constant : Slot(node, shape, p)), baseIndex]);
            Add(output, i, Op.PtrAccessChain, a[0], pointer, address, element);
            return true;
        }
    }
}
