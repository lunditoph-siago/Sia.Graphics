namespace Sia.Shader.Compiler.Spirv;

public static partial class SpirvReader
{
    private sealed partial class PointerPhiLowering
    {
        private readonly Dictionary<uint, uint> _definitionOwners = [];
        private readonly Dictionary<uint, PointerSlot> _slots = [];
        private readonly Dictionary<uint, PointerSlot> _slotAddresses = [];
        private readonly List<SpirvInstruction> _addedSlotGlobals = [];
        private sealed class PointerSlot(SpirvInstruction variable)
        {
            public SpirvInstruction Variable { get; } = variable;
            public HashSet<uint> Sources { get; } = [];
            public HashSet<PointerSlot> Incoming { get; } = [];
            public HashSet<PointerSlot> Related { get; } = [];
            public Dictionary<string, Shape> Shapes { get; } = new(StringComparer.Ordinal);
            public Dictionary<(string Shape, int Position), uint> Indices { get; } = [];
            public uint Selector => Variable.Operands[1];
            public uint Space;
            public bool Active;
        }
        private uint SlotRoot(uint address, HashSet<uint> visited)
        {
            if (!visited.Add(address) || !_definitions.TryGetValue(address, out var i)) return 0;
            var a = i.Operands;
            if (!IsPointer(a[0]) || !IsPointer(_types[a[0]].Operands[2])) return 0;
            return (Op)i.Opcode switch {
                Op.Variable or Op.FunctionParameter => address,
                Op.CopyObject when a.Length == 3 => SlotRoot(a[2], visited),
                Op.AccessChain or Op.InBoundsAccessChain when a.Length == 3 => SlotRoot(a[2], visited),
                _ => 0
            };
        }
        private PointerSlot SlotFor(uint address, SpirvInstruction load)
        {
            if (!_slotAddresses.TryGetValue(address, out var slot)) throw Error("Loaded pointer requires pointer-slot alias specialization.", load);
            void Activate(PointerSlot value)
            {
                if (value.Active) return;
                var i = value.Variable; var a = i.Operands;
                if (value.Space is not (6 or 7) || (Op)i.Opcode == Op.Variable && (a.Length is < 3 or > 4 || a[2] != value.Space))
                    throw Error("Pointer slots require Function or Private storage.", i);
                value.Active = true;
                foreach (var related in value.Related) Activate(related);
            }
            Activate(slot);
            return slot;
        }
        private static IEnumerable<uint> SlotValues(PointerSlot slot)
        {
            var visited = new HashSet<PointerSlot>();
            IEnumerable<uint> Visit(PointerSlot value)
            {
                if (!visited.Add(value)) yield break;
                foreach (var source in value.Sources) yield return source;
                foreach (var parent in value.Incoming) foreach (var source in Visit(parent)) yield return source;
            }
            return Visit(slot).Distinct();
        }
        private IEnumerable<uint> NodeSources(SpirvInstruction instruction) => (Op)instruction.Opcode switch {
            Op.Load => SlotValues(SlotFor(instruction.Operands[2], instruction)),
            Op.FunctionParameter => ParameterSources(instruction),
            Op.Function => ReturnSources(instruction),
            Op.FunctionCall => [instruction.Operands[2]],
            _ => Sources(instruction)
        };
        private bool ActiveSlot(uint id, out PointerSlot slot) => _slotAddresses.TryGetValue(id, out slot!) && slot.Active;

        private void AllocateSlots()
        {
            foreach (var load in _nodes.Values.Where(n => (Op)n.Instruction.Opcode == Op.Load)) {
                var slot = SlotFor(load.Instruction.Operands[2], load.Instruction);
                var expected = _types[slot.Variable.Operands[0]].Operands[2];
                if (!_types[expected].Operands.AsSpan(1).SequenceEqual(_types[load.Instruction.Operands[0]].Operands.AsSpan(1)))
                    throw Error("Pointer-slot load result type mismatch.", load.Instruction);
                foreach (var shape in load.Shapes.Values) {
                    if (shape.Root == 0) continue;
                    var owner = _definitionOwners[shape.Root];
                    if (owner != 0 && owner != _definitionOwners[load.Instruction.Operands[1]])
                        throw Error("Cross-function pointer-slot roots require provenance specialization.", load.Instruction);
                }
            }
            foreach (var slot in _slots.Values.Where(s => s.Active)) {
                var visited = new HashSet<PointerSlot>(); var domain = new Dictionary<string, Shape>();
                void Collect(PointerSlot value)
                {
                    if (!visited.Add(value)) return;
                    foreach (var source in value.Sources) foreach (var shape in _nodes[source].Shapes.Values) domain.TryAdd(shape.Key, shape);
                    foreach (var related in value.Related) Collect(related);
                }
                Collect(slot);
                foreach (var shape in domain.Values.OrderBy(s => s.Tag)) slot.Shapes.Add(shape.Key, shape);
                foreach (var shape in slot.Shapes.Values)
                    for (var p = 0; p < shape.Parts.Length; p++)
                        if (shape.Parts[p].Constant == 0) slot.Indices.Add((shape.Key, p), Id());
            }
        }
        private void UpdateSlotInterfaces(List<SpirvInstruction> output)
        {
            if (binary.Version < 0x10400 || _addedSlotGlobals.Count == 0) return;
            var globals = _addedSlotGlobals.Select(i => i.Operands[1]).ToArray();
            for (var p = 0; p < output.Count; p++) {
                var i = output[p]; if ((Op)i.Opcode != Op.EntryPoint) continue;
                var a = i.Operands;
                if (a.Length < 3) throw Error("Invalid entry point operands.", i);
                _ = SpirvBinary.ReadString(a.AsSpan(2), out var words);
                var listed = a[(2 + words)..].ToHashSet();
                output[p] = i with { Operands = [.. a, .. globals.Where(listed.Add)] };
            }
        }
        private bool RewriteSlotInstruction(SpirvInstruction i, List<SpirvInstruction> output)
        {
            var a = i.Operands; var op = (Op)i.Opcode;
            if (op == Op.Variable && a.Length >= 2 && ActiveSlot(a[1], out var variable)) {
                uint Initial(Func<Node, uint> value) => a.Length == 4 ? value(_nodes[a[3]]) : 0;
                void Declare(uint type, uint id, uint initial)
                {
                    var pointer = FindType(Op.TypePointer, [variable.Space, type]);
                    Add(variable.Space == 6 ? _addedSlotGlobals : output, i, Op.Variable,
                        initial == 0 ? [pointer, id, variable.Space] : [pointer, id, variable.Space, initial]);
                }
                Declare(_uintType, a[1], Initial(n => n.Selector));
                foreach (var shape in variable.Shapes.Values)
                    for (var p = 0; p < shape.Parts.Length; p++) if (shape.Parts[p].Constant == 0)
                        Declare(shape.Parts[p].Type, variable.Indices[(shape.Key, p)], Initial(n => Slot(n, shape, p)));
                return true;
            }
            if (op is Op.CopyObject or Op.AccessChain or Op.InBoundsAccessChain && a.Length >= 3 && ActiveSlot(a[1], out var alias)) {
                Add(output, i, Op.CopyObject, FindType(Op.TypePointer, [alias.Space, _uintType]), a[1], a[2]); return true;
            }
            if (op == Op.CopyMemory && a.Length >= 2 && ActiveSlot(a[0], out var destination)) {
                var source = SlotFor(a[1], i);
                Add(output, i, Op.CopyMemory, [destination.Selector, source.Selector, .. a[2..]]);
                foreach (var shape in destination.Shapes.Values)
                    for (var p = 0; p < shape.Parts.Length; p++) if (shape.Parts[p].Constant == 0)
                        Add(output, i, Op.CopyMemory, [destination.Indices[(shape.Key, p)], source.Indices[(shape.Key, p)], .. a[2..]]);
                return true;
            }
            if (op == Op.Store && a.Length >= 2 && ActiveSlot(a[0], out var target)) {
                var source = _nodes[a[1]];
                Add(output, i, Op.Store, [target.Selector, source.Selector, .. a[2..]]);
                foreach (var shape in target.Shapes.Values)
                    for (var p = 0; p < shape.Parts.Length; p++) if (shape.Parts[p].Constant == 0)
                        Add(output, i, Op.Store, [target.Indices[(shape.Key, p)], Slot(source, shape, p), .. a[2..]]);
                return true;
            }
            if (op == Op.Load && a.Length >= 3 && _nodes.TryGetValue(a[1], out var load)) {
                var slot = _slotAddresses[a[2]];
                Add(output, i, Op.Load, [_uintType, load.Selector, slot.Selector, .. a[3..]]);
                foreach (var shape in load.Shapes.Values)
                    for (var p = 0; p < shape.Parts.Length; p++) if (shape.Parts[p].Constant == 0)
                        Add(output, i, Op.Load, [shape.Parts[p].Type, Slot(load, shape, p), slot.Indices[(shape.Key, p)], .. a[3..]]);
                Materialize(load, output); return true;
            }
            return false;
        }
    }
}
