using Sia.Shader.Compiler.Translation;
using Sia.Shader.Compiler.Translation.Analysis;
using Sia.Shader.Compiler.Translation.Front;
using Sia.Shader.Compiler.Translation.IR;
using Sia.Shader.Compiler.Translation.IR.ControlFlow;
using Sia.Shader.Compiler.Translation.Proc;
using Sia.Shader.Compiler.Translation.Valid;

namespace Sia.Shader.Compiler.Spirv;

public static partial class SpirvReader
{
    private sealed partial class Reader
    {
        private Dictionary<string, ControlFlowFunction>? _nativeGraphs;

        private void ResolveNativeControlFlow(ICollection<CanonicalPassTrace>? traces)
        {
            bool Undefined(Expression expression) => expression is Expression.Undefined
                || expression is Expression.Construct c && c.Components.Any(Undefined);
            var initialSlots = _module.Globals.Where(g => g.Space == AddressSpace.Private && g.Initializer is not null
                && (g.Type is ShaderType.Pointer || Undefined(g.Initializer))).ToArray();
            foreach (var slot in initialSlots) _module.Globals[_module.Globals.IndexOf(slot)] = slot with { Initializer = null };
            var allocations = _rawFunctions.ToDictionary(f => f.Id, f => new Block());
            foreach (var raw in _rawFunctions) {
                allocations[raw.Id].Statements.AddRange(raw.Function.Body.Statements);
                _resolvingMeshFunction = raw.Id;
                foreach (var block in raw.Blocks)
                    foreach (var instruction in block.Instructions) {
                        _current = instruction; LowerInstruction(block.Body);
                    }
                raw.Function.Body.Statements.AddRange(raw.Blocks.SelectMany(b => b.Body.Statements));
                raw.Function.Body.Statements.AddRange(raw.Blocks.Where(b => b.Terminator is { } t && (Op)t.Opcode is Op.Kill or Op.TerminateInvocation)
                    .Select(b => new Statement.InvocationKill {
                        Span = new(b.Terminator!.WordOffset * 4, b.Terminator.WordCount * 4),
                        ExplicitTermination = (Op)b.Terminator.Opcode == Op.TerminateInvocation
                    }));
                foreach (var block in raw.Blocks.Where(b => b.Terminator is { } t && (Op)t.Opcode == Op.EmitMeshTasksEXT)) {
                    _current = block.Terminator!; raw.Function.Body.Statements.Add(NativeTaskEmission(_current.Operands));
                }
            }
            _nativeGraphs = new(StringComparer.Ordinal);
            var slotTraces = new List<CanonicalPassTrace>();
            foreach (var raw in _rawFunctions) {
                var reader = StructuredControlFlowReader.Native(raw.Function, _module);
                var graph = reader.NativeGraph;
                var map = raw.Blocks.Select((block, index) => (block.Id, Block: index == 0 ? reader.NativeCurrent : graph.Block()))
                    .ToDictionary(pair => pair.Id, pair => pair.Block);
                IEnumerable<uint> Targets(RawBlock block) => block.Terminator is { } terminator ? (Op)terminator.Opcode switch {
                    Op.Branch when terminator.Operands.Length >= 1 => [terminator.Operands[0]],
                    Op.BranchConditional when terminator.Operands.Length >= 3 => [terminator.Operands[1], terminator.Operands[2]],
                    Op.Switch when terminator.Operands.Length >= 2 => [terminator.Operands[1], .. terminator.Operands.Skip(3).Where((_, index) => index % 2 == 0)],
                    _ => []
                } : [];
                foreach (var block in raw.Blocks)
                    foreach (var phi in block.Phis) {
                        _current = phi;
                        var a = phi.Operands; var value = graph.Value(Type(a[0]));
                        var labels = a.Skip(3).Where((_, index) => index % 2 == 0).ToArray();
                        if (labels.Distinct().Count() != labels.Length) throw Error("Duplicate phi predecessor.");
                        var predecessors = raw.Blocks.Where(b => Targets(b).Contains(block.Id)).Select(b => b.Id).ToHashSet();
                        if (!predecessors.SetEquals(labels)) throw Error("Phi predecessors must match the native CFG edges.");
                        map[block.Id].Parameters.Add(value); reader.NativeBind(Name(a[1], "r"), value);
                    }
                reader.NativeBody(allocations[raw.Id]);
                if (_entries.Any(e => e.Id == raw.Id)) {
                    var initial = new Block();
                    foreach (var slot in initialSlots)
                        initial.Statements.Add(new Statement.Store(new Expression.Reference(slot.Name, new ShaderType.Pointer(slot.Type, slot.Space, slot.Access)), slot.Initializer!) { Span = slot.Initializer!.Span });
                    reader.NativeBody(initial);
                }
                foreach (var block in raw.Blocks) {
                    reader.NativeBegin(map[block.Id]); reader.NativeBody(block.Body);
                    _current = block.Terminator ?? throw Error("Missing native terminator.");
                    var a = _current.Operands;
                    ControlFlowEdge Edge(uint target)
                    {
                        if (!map.TryGetValue(target, out var destination)) throw Error($"Branch to undefined block %{target}.");
                        var arguments = new List<SsaValue>();
                        foreach (var phi in raw.Blocks.Single(b => b.Id == target).Phis) {
                            _current = phi; var operands = phi.Operands;
                            var incoming = Enumerable.Range(0, (operands.Length - 2) / 2)
                                .Where(i => operands[3 + i * 2] == block.Id).Select(i => operands[2 + i * 2]).ToArray();
                            if (incoming.Length != 1) throw Error(incoming.Length == 0 ? "Missing phi predecessor." : "Duplicate phi predecessor.");
                            if (!_values.TryGetValue(incoming[0], out var expression) || expression.Type != Type(operands[0])
                                && !(expression.Type is ShaderType.Pointer from && Type(operands[0]) is ShaderType.Pointer to && from.Base == to.Base && from.Space == to.Space))
                                throw Error("Undefined or mismatched native phi value.");
                            arguments.Add(expression.Type is ShaderType.Pointer ? reader.NativeAddress(expression) : reader.NativeValue(expression));
                        }
                        return new(destination.Id, arguments);
                    }
                    var op = (Op)_current.Opcode;
                    ControlFlowTerminator terminator;
                    switch (op) {
                        case Op.Branch:
                            Count(1, 1); terminator = new ControlFlowTerminator.Branch(Edge(a[0])); break;
                        case Op.BranchConditional:
                            Count(3, 5); var condition = reader.NativeValue(Value(a[0]));
                            terminator = new ControlFlowTerminator.Conditional(condition, Edge(a[1]), Edge(a[2])); break;
                        case Op.Switch:
                            Count(2);
                            if ((a.Length - 2) % 2 != 0) throw Error("64-bit switch selectors are not supported yet.");
                            var selector = reader.NativeValue(Value(a[0])); var cases = new List<ControlFlowCase>();
                            for (var i = 2; i < a.Length; i += 2) {
                                var literal = DecodeLiteral(selector.Type, a.AsSpan(i, 1)) as Expression.Literal ?? throw Error("Invalid switch value.");
                                cases.Add(new([literal], Edge(a[i + 1])));
                            }
                            terminator = new ControlFlowTerminator.Switch(selector, cases, Edge(a[1])); break;
                        case Op.Return:
                            Count(0, 0); terminator = new ControlFlowTerminator.Return { Span = new(_current.WordOffset * 4, _current.WordCount * 4) }; break;
                        case Op.ReturnValue:
                            if (raw.Function.ReturnType is ShaderType.Pointer && a.Length != 1)
                                throw Error("Invalid native pointer return operands.");
                            Count(1, 1);
                            if (!_values.TryGetValue(a[0], out var returned) || returned.Type != raw.Function.ReturnType)
                                throw Error(raw.Function.ReturnType is ShaderType.Pointer
                                    ? "Native return references an undefined pointer or mismatched pointer type."
                                    : "Native return references an undefined value or mismatched return type.");
                            terminator = new ControlFlowTerminator.Return(returned.Type is ShaderType.Pointer
                                ? reader.NativeAddress(returned) : reader.NativeValue(returned)) { Span = new(_current.WordOffset * 4, _current.WordCount * 4) }; break;
                        case Op.Unreachable:
                            Count(0, 0); terminator = new ControlFlowTerminator.Unreachable(new(_current.WordOffset * 4, _current.WordCount * 4)); break;
                        case Op.Kill:
                        case Op.TerminateInvocation:
                            Count(0, 0); ValidateInvocationFeature(op);
                            terminator = new ControlFlowTerminator.InvocationKill(new(_current.WordOffset * 4, _current.WordCount * 4),
                                ExplicitTermination: op == Op.TerminateInvocation); break;
                        case Op.EmitMeshTasksEXT:
                            var dispatch = NativeTaskEmission(a);
                            terminator = new ControlFlowTerminator.TaskDispatch(reader.NativeValue(dispatch.Dimensions), dispatch.Payload, dispatch.Span); break;
                        default: throw Error("Native terminator requires canonical migration.");
                    }
                    reader.NativeCurrent.Terminator = terminator;
                    if (block.Continuing is uint continuing) {
                        if (block.Merge is not uint merge || !map.ContainsKey(continuing) || !map.ContainsKey(merge))
                            throw Error("Undefined native loop merge/continue block.");
                        graph.Loops.Add(map[block.Id].Id, new(map[continuing].Id, map[merge].Id));
                    }
                    else if (block.Merge is uint merge) {
                        if (!map.ContainsKey(merge)) throw Error("Undefined native selection merge block.");
                        graph.SelectionMerges.Add(reader.NativeCurrent.Id, map[merge].Id);
                    }
                }
                ControlFlowAnalysis.RemoveUnreachable(graph);
                PointerAccessInference.Run(graph);
                ControlFlowVerifier.Validate(graph, _module);
                NativePointerValidator.ValidateBeforeExpansion(graph, _module, _fullVariablePointers);
                var slots = graph.Blocks.SelectMany(b => b.Instructions).Any(i => i.Operation is ValueOperation.Local
                    && i.Result?.Type is ShaderType.Pointer { Base: ShaderType.Pointer });
                if (slots) {
                    var before = traces is null ? null : ControlFlowPrinter.Write(graph);
                    LocalValuePromotion.Run(graph); ControlFlowVerifier.Validate(graph, _module);
                    if (traces is not null) slotTraces.Add(new(raw.Function.Name, "native-slot-promotion", before!, ControlFlowPrinter.Write(graph),
                        "loaded address snapshots, source effects and native CFG topology", "SSA definitions and address origins"));
                }
                _nativeGraphs.Add(raw.Function.Name, graph);
            }
            var pointerOperations = _nativeGraphs.Values.Any(PointerAliasAnalysis.HasPointerOperations);
            var referenceHelpers = _nativeGraphs.Where(p => PointerAliasAnalysis.HasPointerOperations(p.Value)
                || p.Value.Blocks.SelectMany(b => b.Instructions).Any(i =>
                    i.Operation is ValueOperation.Symbol && i.Result?.Type is ShaderType.Pointer { Space: AddressSpace.Private, Base: ShaderType.Pointer }))
                .Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
            bool referencesChanged;
            do {
                referencesChanged = false;
                foreach (var (name, graph) in _nativeGraphs)
                    if (graph.Blocks.SelectMany(b => b.Instructions).Any(i => i.Operation is ValueOperation.Call c && referenceHelpers.Contains(c.Function)))
                        referencesChanged |= referenceHelpers.Add(name);
            } while (referencesChanged);
            if (referenceHelpers.Count != 0 || _nativeGraphs.Values.SelectMany(g => g.Blocks).SelectMany(b => b.Instructions).Any(i =>
                i.Operation is ValueOperation.Call call && call.Arguments.Any(a => a.Type is ShaderType.Pointer { Base: ShaderType.Pointer }))) {
                var originalGraphs = _nativeGraphs;
                _nativeGraphs = new(StringComparer.Ordinal);
                foreach (var (name, graph) in originalGraphs) {
                    var before = traces is null ? null : ControlFlowPrinter.Write(graph);
                    var expanded = CanonicalHelperInliner.Run(graph, _module, StructuredControlFlowReader.ReadHelperGraph,
                        originalGraphs, calleeEffects: null, expandPointerSlots: true, expandFunctions: referenceHelpers);
                    LocalValuePromotion.Run(expanded); ControlFlowVerifier.Validate(expanded, _module);
                    _nativeGraphs.Add(name, expanded);
                    if (traces is not null && !ReferenceEquals(graph, expanded)) slotTraces.Add(new(name,
                        pointerOperations ? "native-reference-helper-expansion" : "native-slot-helper-expansion", before!, ControlFlowPrinter.Write(expanded),
                        "argument snapshots, actual slot addresses and callee effect order", "CFG topology, SSA definitions and call summaries"));
                }
                var remainingCalls = _nativeGraphs.Values.SelectMany(g => g.Blocks).SelectMany(b => b.Instructions)
                    .Select(i => i.Operation).OfType<ValueOperation.Call>().Select(c => c.Function).ToHashSet(StringComparer.Ordinal);
                foreach (var raw in _rawFunctions.Where(f => (f.Function.Arguments.Any(a => a.Type is ShaderType.Pointer { Base: ShaderType.Pointer })
                    || referenceHelpers.Contains(f.Function.Name)) && !remainingCalls.Contains(f.Function.Name) && !_entries.Any(e => e.Id == f.Id))) {
                    _nativeGraphs.Remove(raw.Function.Name); _module.Functions.Remove(raw.Function);
                }
            }
            foreach (var graph in _nativeGraphs.Values)
                foreach (var instruction in graph.Blocks.SelectMany(b => b.Instructions))
                    if (instruction is { Operation: ValueOperation.Local or ValueOperation.Symbol, Result: { Type: ShaderType.Pointer { Base: ShaderType.Pointer } } slot }
                        && slot.Type is ShaderType.Pointer { Space: AddressSpace.Function or AddressSpace.Private }
                        && (instruction.Operation is ValueOperation.Local || _module.Globals.Any(g => g.Name == ((ValueOperation.Symbol)instruction.Operation).Name))
                        && !LocalValuePromotion.IsDefinitelyAssigned(graph, slot))
                        throw new ShaderException(DiagnosticStage.SpirvParse, "Native " + graph.Signature.Name + ": pointer slot has no initialized finite provenance on every incoming path.");
            if (traces is not null) foreach (var trace in slotTraces) traces.Add(trace);
        }
    }
}
