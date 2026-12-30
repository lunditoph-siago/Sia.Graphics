using Root = Sia.Shader.Compiler.Translation.Proc.PointerAliasAnalysis.Root;
using Sia.Shader.Compiler.Translation.Analysis;
using Sia.Shader.Compiler.Translation.IR;
using Sia.Shader.Compiler.Translation.IR.ControlFlow;

namespace Sia.Shader.Compiler.Translation.Proc;

internal static partial class UniformityAnalysis
{
    private sealed class CanonicalAnalysis(Module module, ControlFlowFunction graph, Func<string, Summary> callee,
        ISet<(string Function, int Value)>? divergentCollectives, IReadOnlySet<string> uniformGlobals)
    {
        private readonly Node _start = new(new(Source.Control));
        private readonly Node _nonUniform = new(new(Source.NonUniform));
        private readonly Node _returns = new();
        private readonly Node _nonReturningControl = new();
        private readonly Dictionary<int, Node> _callExits = [];
        private readonly Dictionary<int, Node> _values = [];
        private readonly Dictionary<int, Node> _controls = [];
        private readonly Dictionary<int, HashSet<Root>> _origins = PointerAliasAnalysis.Origins(module, graph);
        private readonly HashSet<int> _partial = [];
        private readonly Dictionary<int, Node> _pointerOutputs = [];
        private readonly List<(Node Node, DiagnosticSeverity Severity, string? Rule, string Cause, SourceSpan Span, (string Function, int Value)? Collective)> _requirements = [];
        private readonly Dictionary<string, GlobalVariable> _globals = module.Globals.ToDictionary(g => g.Name, StringComparer.Ordinal);

        private Node Value(SsaValue value) => _values[value.Id];
        private IEnumerable<Root> Roots(SsaValue value) => _origins.GetValueOrDefault(value.Id) ?? [];
        private DiagnosticSeverity Severity(string? rule, ControlFlowInstruction instruction) => rule is null ? DiagnosticSeverity.Error
            : instruction.DiagnosticFilters.Concat(graph.Signature.DiagnosticFilters).Concat(module.DiagnosticFilters)
                .FirstOrDefault(f => f.Namespace is null && f.Rule == rule)?.Severity ?? DiagnosticSeverity.Error;
        private void Require(Node value, string? rule, string cause, ControlFlowInstruction instruction, DiagnosticSeverity? severity = null,
            (string Function, int Value)? collective = null)
        {
            var selected = severity ?? Severity(rule, instruction);
            if (selected != DiagnosticSeverity.Off) _requirements.Add((value, selected, rule, cause, instruction.Span, collective));
        }

        public Summary Run(List<UniformityDiagnostic> diagnostics)
        {
            var arguments = graph.Signature.Arguments.Select((a, i) => (a, i)).ToDictionary(p => p.a.Name, StringComparer.Ordinal);
            foreach (var block in graph.Blocks) {
                _controls.Add(block.Id, Join(_start));
                _callExits.Add(block.Id, new());
                foreach (var value in block.Parameters.Concat(block.Instructions.Where(i => i.Result is not null).Select(i => i.Result!.Value)))
                    _values.Add(value.Id, new());
            }
            var blocks = graph.Blocks.ToDictionary(b => b.Id);
            foreach (var pair in ControlFlowAnalysis.ControlDependencies(graph))
                foreach (var branch in pair.Value) _controls[pair.Key].Edges.UnionWith(blocks[branch].Terminator!.Operands.Select(Value));
            var predecessors = ControlFlowAnalysis.Predecessors(graph);
            var canLeave = graph.Blocks.ToDictionary(b => b.Id,
                b => !b.Instructions.Any(i => i.Operation is ValueOperation.Call call && !callee(call.Function).MayReturn));
            var live = new HashSet<int>(); var pending = new Stack<int>(); pending.Push(graph.Entry);
            while (pending.TryPop(out var id)) {
                if (!live.Add(id)) continue;
                if (!canLeave[id]) continue;
                foreach (var edge in blocks[id].Terminator!.Edges) pending.Push(edge.Target);
            }
            foreach (var incoming in predecessors.Values)
                incoming.RemoveAll(p => !live.Contains(p.Block.Id) || !canLeave[p.Block.Id]);
            foreach (var block in graph.Blocks) foreach (var predecessor in predecessors[block.Id]) {
                _controls[block.Id].Edges.Add(_callExits[predecessor.Block.Id]);
                _callExits[block.Id].Edges.Add(_callExits[predecessor.Block.Id]);
            }
            var mayReturn = false;
            foreach (var block in graph.Blocks)
                for (var i = 0; i < block.Parameters.Count; i++) {
                    var incoming = predecessors[block.Id].Select(p => (p.Block, Value: p.Edge.Arguments[i])).ToArray();
                    var node = Value(block.Parameters[i]); node.Edges.UnionWith(incoming.Select(p => Value(p.Value)));
                    if (incoming.Select(p => p.Value.Id).Distinct().Skip(1).Any()) node.Edges.UnionWith(incoming.Select(p => _controls[p.Block.Id]));
                }
            ComputePartialPointers(arguments);
            var roots = _origins.Values.SelectMany(r => r).Where(r => r.Local != 0 || r.Parameter >= 0
                && graph.Signature.Arguments[r.Parameter].Type is ShaderType.Pointer { Space: AddressSpace.Function }).Distinct().ToArray();
            var entries = graph.Blocks.ToDictionary(b => b.Id, _ => roots.ToDictionary(r => r, _ => new Node()));
            var exits = graph.Blocks.ToDictionary(b => b.Id, _ => roots.ToDictionary(r => r, _ => new Node()));
            foreach (var root in roots) {
                if (root.Parameter >= 0) {
                    entries[graph.Entry][root].Edges.Add(new(new(Source.Contents, root.Parameter)));
                    _pointerOutputs.Add(root.Parameter, new());
                }
                else entries[graph.Entry][root].Edges.Add(_start);
            }
            foreach (var block in graph.Blocks)
                foreach (var predecessor in predecessors[block.Id])
                    foreach (var root in roots) entries[block.Id][root].Edges.Add(exits[predecessor.Block.Id][root]);
            foreach (var block in graph.Blocks) {
                if (!live.Contains(block.Id)) continue;
                var control = _controls[block.Id]; var memory = new Dictionary<Root, Node>(entries[block.Id]);
                var aborted = false;
                foreach (var instruction in block.Instructions) {
                    Node result;
                    switch (instruction.Operation) {
                        case ValueOperation.Symbol symbol:
                            result = arguments.TryGetValue(symbol.Name, out var argument)
                                ? Join(control, graph.Signature.Stage is null ? new(new(Source.Argument, argument.i))
                                    : UniformInput(argument.a.Type, argument.a.Binding, graph.Signature.Stage) ? _start : _nonUniform)
                                : control;
                            break;
                        case ValueOperation.Local allocation:
                            if (instruction.Result is { } local) foreach (var root in Roots(local)) memory[root] = allocation.ZeroInitialize ? control : Join(control, _nonUniform);
                            result = control; break;
                        case ValueOperation.Load load: result = Read(load.Pointer, control, memory); break;
                        case ValueOperation.HelperInvocation or ValueOperation.Undefined: result = Join(control, _nonUniform); break;
                        case ValueOperation.Store store: Store(store.Pointer, Value(store.Value), control, memory); result = control; break;
                        case ValueOperation.Call call:
                            result = Call(call, instruction, ref control, memory, _callExits[block.Id]);
                            aborted = !callee(call.Function).MayReturn; break;
                        case ValueOperation.Builtin builtin: result = Builtin(builtin, instruction, control); break;
                        case ValueOperation.Barrier barrier:
                            if (barrier.Control) Require(control, barrier.Subgroup ? "subgroup_uniformity" : null, "barrier", instruction);
                            result = control; break;
                        case ValueOperation.MeshSetOutputs:
                            Require(control, null, "mesh output publication", instruction);
                            result = control; break;
                        default: result = Join(instruction.Operation.Operands.Select(Value).Prepend(control).ToArray()); break;
                    }
                    if (instruction.Result is { } value) Value(value).Edges.Add(result);
                    if (aborted) break;
                }
                foreach (var root in roots) exits[block.Id][root].Edges.Add(memory[root]);
                if (!aborted && block.Terminator is ControlFlowTerminator.Return ret) {
                    mayReturn = true;
                    if (ret.Value is { } value) _returns.Edges.Add(Join(control, Value(value)));
                    foreach (var pair in _pointerOutputs) pair.Value.Edges.Add(Join(control, memory[new Root(pair.Key)]));
                }
                if (!aborted && block.Terminator is ControlFlowTerminator.Unreachable or ControlFlowTerminator.InvocationKill or ControlFlowTerminator.TaskDispatch)
                    _nonReturningControl.Edges.Add(control);
                if (!aborted && block.Terminator is ControlFlowTerminator.TaskDispatch dispatch)
                    _requirements.Add((control, DiagnosticSeverity.Error, null, "task dispatch", dispatch.Span, null));
            }
            return Finish(graph.Signature.Name, _returns, _pointerOutputs, _requirements, diagnostics, _nonReturningControl, mayReturn, divergentCollectives);
        }

        private void ComputePartialPointers(Dictionary<string, (FunctionArgument a, int i)> arguments)
        {
            bool changed;
            do {
                changed = false;
                foreach (var instruction in graph.Blocks.SelectMany(b => b.Instructions)) {
                    if (instruction.Result is not { Type: ShaderType.Pointer } result) continue;
                    var projected = instruction.Operation switch {
                        ValueOperation.Access or ValueOperation.Member or ValueOperation.Swizzle => true,
                        ValueOperation.Symbol symbol when arguments.TryGetValue(symbol.Name, out var argument)
                            => argument.a.Type is ShaderType.Pointer { Base: not ShaderType.Scalar },
                        ValueOperation.Let let => _partial.Contains(let.Value.Id),
                        ValueOperation.Select select => _partial.Contains(select.Accept.Id) || _partial.Contains(select.Reject.Id),
                        _ => false
                    };
                    if (projected) changed |= _partial.Add(result.Id);
                }
                var blocks = graph.Blocks.ToDictionary(b => b.Id);
                foreach (var edge in graph.Blocks.SelectMany(b => b.Terminator!.Edges))
                    for (var i = 0; i < edge.Arguments.Count; i++)
                        if (_partial.Contains(edge.Arguments[i].Id)) changed |= _partial.Add(blocks[edge.Target].Parameters[i].Id);
            } while (changed);
        }

        private Node Read(SsaValue pointer, Node control, Dictionary<Root, Node> memory)
        {
            var contents = Roots(pointer).Select(root => memory.TryGetValue(root, out var value) ? value
                : root.Global is { } name && _globals.TryGetValue(name, out var global)
                    && (global.Space is AddressSpace.Uniform or AddressSpace.Immediate or AddressSpace.Handle || (global.Access & StorageAccess.Write) == 0 || uniformGlobals.Contains(name))
                    ? control : _nonUniform).ToArray();
            return Join(contents.Prepend(Value(pointer)).Prepend(control).Concat(contents.Length == 0 ? [_nonUniform] : []).ToArray());
        }
        private void Store(SsaValue pointer, Node value, Node control, Dictionary<Root, Node> memory)
        {
            var roots = Roots(pointer).ToArray();
            foreach (var root in roots) if (memory.TryGetValue(root, out var previous))
                memory[root] = _partial.Contains(pointer.Id) || roots.Length > 1 ? Join(control, Value(pointer), value, previous) : Join(control, Value(pointer), value);
        }
        private Node Call(ValueOperation.Call call, ControlFlowInstruction instruction, ref Node control, Dictionary<Root, Node> memory, Node exit)
        {
            var inputControl = control;
            var arguments = call.Arguments.Select(Value).ToArray();
            var contents = call.Arguments.Select(a => a.Type is ShaderType.Pointer ? Read(a, inputControl, memory) : inputControl).ToArray();
            Node Bind(IEnumerable<Dependency> dependencies) => Join(dependencies.Select(d => d.Source switch {
                Source.Control => inputControl,
                Source.NonUniform => _nonUniform,
                Source.Argument => d.Index < arguments.Length ? arguments[d.Index] : _nonUniform,
                Source.Contents => d.Index < contents.Length ? contents[d.Index] : _nonUniform,
                _ => _nonUniform
            }).ToArray());
            var summary = callee(call.Function);
            foreach (var requirement in summary.Requirements)
                Require(Bind(requirement.Dependencies), requirement.Rule, call.Function + " -> " + requirement.Cause, instruction, requirement.Severity, requirement.Collective);
            var writes = summary.Contents.Select(p => (p.Key, Value: Bind(p.Value))).ToArray();
            foreach (var write in writes) if (write.Key < call.Arguments.Count) Store(call.Arguments[write.Key], write.Value, control, memory);
            var result = Join(control, Bind(summary.Result));
            if (summary.NonReturningControl.Count != 0 || !summary.MayReturn) {
                var abortControl = Join(control, Bind(summary.NonReturningControl));
                exit.Edges.Add(abortControl); _nonReturningControl.Edges.Add(abortControl);
                control = abortControl;
            }
            return result;
        }
        private Node Builtin(ValueOperation.Builtin builtin, ControlFlowInstruction instruction, Node control)
            => BuiltinValue(builtin.Function, builtin.Arguments.Select(Value).ToArray(), builtin.Arguments.FirstOrDefault().Type, control, _nonUniform,
                (value, rule, cause) => Require(value, rule, cause, instruction, collective:
                    builtin.Function == "workgroupUniformLoad" && instruction.Result is { } result ? (graph.Signature.Name, result.Id) : null));
    }
}
