using Sia.Shader.Compiler.Translation.Analysis;
using Sia.Shader.Compiler.Translation.IR;
using Sia.Shader.Compiler.Translation.IR.ControlFlow;

namespace Sia.Shader.Compiler.Translation.Front;

internal sealed class StructuredControlFlowReader
{
    private readonly ControlFlowFunction _function;
    private ControlFlowBlock _current;
    private readonly Stack<Dictionary<string, SsaValue>> _scopes = [];
    private readonly Stack<int> _breaks = [];
    private readonly Stack<int> _continues = [];
    private readonly Stack<IReadOnlyList<DiagnosticFilter>> _diagnosticScopes = [];
    private readonly HashSet<string> _callees;
    private readonly Dictionary<string, ShaderType> _symbols;
    private readonly IReadOnlyDictionary<string, ShaderEffects> _calleeEffects;
    private bool _nativeMemory;
    private sealed class Unsupported(string feature) : Exception(feature);
    private StructuredControlFlowReader(ShaderFunction signature, Module module,
        IReadOnlyDictionary<string, ShaderEffects>? effects = null, bool native = false)
    {
        _function = new(signature); _current = _function.Block(); _function.Entry = _current.Id;
        _calleeEffects = effects ?? ShaderEffectAnalysis.Compute(module); _nativeMemory = native;
        _callees = module.Functions.Where(f => (f.ReturnType is ShaderType.Void or ShaderType.Pointer || CanonicalTypes.Data(f.ReturnType) || CanonicalTypes.Resource(f.ReturnType))
            && f.Arguments.All(a => CanonicalTypes.Data(a.Type)
                || a.Type is ShaderType.Pointer or ShaderType.Image or ShaderType.Sampler or ShaderType.AccelerationStructure))
            .Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
        _symbols = module.Globals.ToDictionary(g => g.Name, g => g.Space == AddressSpace.Handle ? g.Type
            : (ShaderType)new ShaderType.Pointer(g.Type, g.Space, g.Access), StringComparer.Ordinal);
        foreach (var constant in module.Constants) _symbols.Add(constant.Name, constant.Type);
        foreach (var argument in signature.Arguments) _symbols[argument.Name] = argument.Type;
    }

    internal static bool ReadHelperGraph(ShaderFunction function, Module module,
        out ControlFlowFunction? graph, out string? reason, IReadOnlyDictionary<string, ShaderEffects> effects)
        => TryRead(function, module, out graph, out reason, effects);

    public static bool TryRead(ShaderFunction input, Module module, out ControlFlowFunction? output, out string? deferredFeature,
        IReadOnlyDictionary<string, ShaderEffects>? calleeEffects = null, bool native = false)
    {
        output = null; deferredFeature = null;
        if (!(input.ReturnType is ShaderType.Void or ShaderType.Pointer || CanonicalTypes.Data(input.ReturnType) || CanonicalTypes.Resource(input.ReturnType))) {
            deferredFeature = "unsupported return data"; return false;
        }
        try {
            var reader = new StructuredControlFlowReader(input, module, calleeEffects, native);
            reader.Body(input.Body);
            reader._current.Terminator ??= input.ReturnType is ShaderType.Void ? new ControlFlowTerminator.Return()
                : new ControlFlowTerminator.Unreachable();
            output = reader._function; return true;
        }
        catch (Unsupported exception) { deferredFeature = exception.Message; return false; }
    }

    internal static StructuredControlFlowReader Native(ShaderFunction signature, Module module)
    {
        var reader = new StructuredControlFlowReader(signature, module);
        reader._nativeMemory = true;
        reader._scopes.Push(new(StringComparer.Ordinal));
        reader._diagnosticScopes.Push(signature.DiagnosticFilters);
        return reader;
    }
    internal ControlFlowFunction NativeGraph => _function;
    internal ControlFlowBlock NativeCurrent => _current;
    internal void NativeBegin(ControlFlowBlock block) => _current = block;
    internal void NativeBind(string name, SsaValue value) => _scopes.Peek().Add(name, value);
    internal void NativeBody(Block body)
    {
        try { Body(body, scope: false); }
        catch (Unsupported exception) { throw new ShaderException(DiagnosticStage.SpirvParse, "Native CFG requires further translation: " + exception.Message); }
    }
    internal SsaValue NativeValue(Expression expression) => NativeExpression(expression, place: false);
    internal SsaValue NativeAddress(Expression expression) => NativeExpression(expression, place: true);
    private SsaValue NativeExpression(Expression expression, bool place)
    {
        try { return place ? Place(expression) : Expr(expression); }
        catch (Unsupported exception) { throw new ShaderException(DiagnosticStage.SpirvParse, "Native CFG requires further translation: " + exception.Message, expression.Span); }
    }

    private SsaValue Emit(ShaderType type, ValueOperation operation, SourceSpan span = default)
    {
        var value = _function.Value(type);
        Add(new(value, operation, span)); return value;
    }
    private void Add(ControlFlowInstruction instruction) => _current.Instructions.Add(instruction with {
        DiagnosticFilters = _diagnosticScopes.SelectMany(s => s).DistinctBy(f => (f.Namespace, f.Rule)).ToArray()
    });
    private SsaValue Expr(Expression expression)
    {
        switch (expression) {
            case Expression.HelperInvocation query:
                return Emit(ShaderType.Bool, new ValueOperation.HelperInvocation(), query.Span);
            case Expression.Reference reference:
                return Reference(reference, place: false);
            case Expression.Undefined undefined when _nativeMemory:
                return Emit(undefined.Type, new ValueOperation.Undefined(), undefined.Span);
            case Expression.Literal literal when CanonicalTypes.Data(literal.Type):
                return Emit(literal.Type, new ValueOperation.Literal(literal.Value), literal.Span);
            case Expression.Construct construct when CanonicalTypes.Data(construct.Type):
                return Emit(construct.Type, new ValueOperation.Construct(construct.Components.Select(Expr).ToArray()), construct.Span);
            case Expression.Construct { Type: ShaderType.Pointer, Components.Count: 0 } construct when _nativeMemory:
                return Emit(construct.Type, new ValueOperation.Construct([]), construct.Span);
            case Expression.Load load when CanonicalTypes.Data(load.Type) || _nativeMemory && (load.Type is ShaderType.Pointer || CanonicalTypes.Resource(load.Type)):
                return Emit(load.Type, new ValueOperation.Load(Place(load.Pointer), load.MemoryAccess), load.Span);
            case Expression.Unary unary when CanonicalTypes.Data(unary.Type) && unary.Operator is "!" or "~" or "-":
                return Emit(unary.Type, new ValueOperation.Unary(unary.Operator, Expr(unary.Operand)), unary.Span);
            case Expression.Unary { Operator: "&", Type: ShaderType.Pointer } address:
                return Place(address.Operand);
            case Expression.Binary binary when _nativeMemory && binary.Left.Type is ShaderType.Pointer && binary.Right.Type is ShaderType.Pointer:
                return Emit(binary.Type, new ValueOperation.Binary(binary.Operator, Place(binary.Left), Place(binary.Right)), binary.Span);
            case Expression.Binary { Operator: "+", Type: ShaderType.Pointer } binary when _nativeMemory:
                return Emit(binary.Type, new ValueOperation.Binary("+", Place(binary.Left), Expr(binary.Right)), binary.Span);
            case Expression.Binary binary when CanonicalTypes.Data(binary.Type) && CanonicalTypes.Data(binary.Left.Type) && CanonicalTypes.Data(binary.Right.Type):
                if (binary.Operator is "&&" or "||") return ShortCircuit(binary);
                var left = Expr(binary.Left); var right = Expr(binary.Right);
                return Emit(binary.Type, new ValueOperation.Binary(binary.Operator, left, right), binary.Span);
            case Expression.Convert convert when CanonicalTypes.Data(convert.Type) && CanonicalTypes.Data(convert.Operand.Type):
                return Emit(convert.Type, new ValueOperation.Convert(Expr(convert.Operand), convert.Bitcast), convert.Span);
            case Expression.Access access:
                if (IsPlace(access)) return AddressOrRead(access);
                var root = Expr(access.Base); var index = Expr(access.Index);
                return Emit(access.Type, new ValueOperation.Access(root, index), access.Span);
            case Expression.Member member:
                if (IsPlace(member)) return AddressOrRead(member);
                return Emit(member.Type, new ValueOperation.Member(Expr(member.Base), member.Name), member.Span);
            case Expression.Swizzle swizzle when CanonicalTypes.Data(swizzle.Type):
                return Emit(swizzle.Type, new ValueOperation.Swizzle(Expr(swizzle.Vector), swizzle.Components), swizzle.Span);
            case Expression.Call call when call.Binding == CallBinding.Function && (CanonicalTypes.Data(call.Type) || call.Type is ShaderType.Pointer || CanonicalTypes.Resource(call.Type)) && _callees.Contains(call.Function):
                return Emit(call.Type, Call(call), call.Span);
            case Expression.Call call when call.Binding == CallBinding.Builtin && ShaderBuiltinEffects.IsKnown(call.Function) && call.Type is not ShaderType.Void:
                return Emit(call.Type, new ValueOperation.Builtin(call.Function, call.Arguments.Select(Expr).ToArray(), call.Type, call.AtomicMemory, call.MemoryAccess, call.ImageAccess), call.Span);
            case Expression.Select select when CanonicalTypes.Data(select.Type):
                return Emit(select.Type, new ValueOperation.Select(Expr(select.Condition), Expr(select.Accept), Expr(select.Reject)), select.Span);
            case Expression.Select select when select.Type is ShaderType.Pointer:
                var predicate = Expr(select.Condition); var selected = Place(select.Accept); var other = Place(select.Reject);
                var yes = _function.Block(); var no = _function.Block(); var join = _function.Block();
                var selectedAddress = _function.Value(selected.Type); join.Parameters.Add(selectedAddress);
                _function.SelectionMerges.Add(_current.Id, join.Id);
                _current.Terminator = new ControlFlowTerminator.Conditional(predicate, new(yes.Id), new(no.Id));
                yes.Terminator = new ControlFlowTerminator.Branch(new(join.Id, [selected]));
                no.Terminator = new ControlFlowTerminator.Branch(new(join.Id, [other]));
                _current = join; return selectedAddress;
            case Expression.Call call:
                throw new Unsupported("Call " + call.Function);
            default: throw new Unsupported(expression.GetType().Name + ": " + expression.Type);
        }
    }

    private ValueOperation.Call Call(Expression.Call call) => new(call.Function, call.Arguments.Select(Expr).ToArray(),
        call.Type, call.AtomicMemory, call.MemoryAccess, _calleeEffects[call.Function]);

    private SsaValue Place(Expression expression)
    {
        if (expression is Expression.Reference reference) return Reference(reference, place: true);
        if (expression is Expression.Unary { Operator: "*" } dereference) return Expr(dereference.Operand);
        if (expression is Expression.Access access) {
            var root = Place(access.Base);
            if (root.Type is not ShaderType.Pointer pointer) throw new Unsupported("non-addressable index target");
            var element = access.Type is ShaderType.Pointer p ? p.Base : access.Type;
            return Emit(new ShaderType.Pointer(element, pointer.Space, pointer.Access), new ValueOperation.Access(root, Expr(access.Index)), access.Span);
        }
        if (expression is Expression.Member member) {
            var root = Place(member.Base);
            if (root.Type is not ShaderType.Pointer pointer) throw new Unsupported("non-addressable member target");
            var field = member.Type is ShaderType.Pointer p ? p.Base : member.Type;
            return Emit(new ShaderType.Pointer(field, pointer.Space, pointer.Access), new ValueOperation.Member(root, member.Name), member.Span);
        }
        return Expr(expression);
    }

    private bool IsPlace(Expression expression) => expression switch {
        Expression.Reference reference => _scopes.SelectMany(s => s).FirstOrDefault(p => p.Key == reference.Name).Value.Type is ShaderType.Pointer
            || !_scopes.Any(s => s.ContainsKey(reference.Name)) && _symbols.GetValueOrDefault(reference.Name) is ShaderType.Pointer,
        Expression.Access access => IsPlace(access.Base),
        Expression.Member member => IsPlace(member.Base),
        Expression.Unary { Operator: "*", Operand.Type: ShaderType.Pointer } => true,
        _ => false
    };

    private SsaValue AddressOrRead(Expression expression)
    {
        var address = Place(expression);
        return expression.Type is ShaderType.Pointer ? address : Emit(expression.Type, new ValueOperation.Load(address), expression.Span);
    }

    private SsaValue Reference(Expression.Reference reference, bool place)
    {
        SsaValue? binding = null;
        foreach (var scope in _scopes) if (scope.TryGetValue(reference.Name, out var local)) { binding = local; break; }
        var value = binding ?? Emit(_symbols.GetValueOrDefault(reference.Name, reference.Type), new ValueOperation.Symbol(reference.Name), reference.Span);
        if (!place && value.Type is ShaderType.Pointer pointer && pointer.Base == reference.Type)
            return Emit(reference.Type, new ValueOperation.Load(value), reference.Span);
        return value;
    }

    private SsaValue ShortCircuit(Expression.Binary binary)
    {
        var left = Expr(binary.Left);
        var right = _function.Block(); var skipped = _function.Block(); var join = _function.Block();
        var result = _function.Value(ShaderType.Bool); join.Parameters.Add(result);
        _function.SelectionMerges.Add(_current.Id, join.Id);
        _current.Terminator = binary.Operator == "&&"
            ? new ControlFlowTerminator.Conditional(left, new(right.Id), new(skipped.Id))
            : new ControlFlowTerminator.Conditional(left, new(skipped.Id), new(right.Id));
        _current = right; var value = Expr(binary.Right);
        _current.Terminator = new ControlFlowTerminator.Branch(new(join.Id, [value]));
        _current = skipped; value = Emit(ShaderType.Bool, new ValueOperation.Literal(binary.Operator == "||"));
        _current.Terminator = new ControlFlowTerminator.Branch(new(join.Id, [value]));
        _current = join; return result;
    }

    private void Body(Block input, bool scope = true)
    {
        if (input.DiagnosticFilters.Count != 0 && !ReferenceEquals(input, _function.Signature.Body))
            _function.DiagnosticRanges.Add(input.DiagnosticFilters.ToArray());
        _diagnosticScopes.Push(input.DiagnosticFilters);
        if (scope) _scopes.Push(new(StringComparer.Ordinal));
        foreach (var statement in input.Statements) {
            if (_current.Terminator is not null) break;
            switch (statement) {
                case Statement.Declare { Mutable: true, Type: ShaderType.RayQuery, Initializer: null } query:
                    var handle = Emit(new ShaderType.Pointer(query.Type, AddressSpace.Function),
                        new ValueOperation.Local(query.Name, false), query.Span);
                    _scopes.Peek().Add(query.Name, handle); break;
                case Statement.Declare declare when CanonicalTypes.Data(declare.Type)
                    || (!declare.Mutable || _nativeMemory) && declare.Type is ShaderType.Pointer
                    || !declare.Mutable && CanonicalTypes.Resource(declare.Type)
                    || _nativeMemory && !declare.Initialize && CanonicalTypes.Resource(declare.Type):
                    if (declare.Mutable) {
                        var initializer = declare.Initializer ?? (declare.Initialize ? new Expression.Construct(declare.Type, []) { Span = declare.Span } : null);
                        SsaValue? value = initializer is null ? null : Expr(initializer);
                        var local = Emit(new ShaderType.Pointer(declare.Type, AddressSpace.Function),
                            new ValueOperation.Local(declare.Name, declare.Initialize && declare.Type is not ShaderType.Pointer), declare.Span);
                        _scopes.Peek().Add(declare.Name, local);
                        if (value is { } initial) Add(new(null, new ValueOperation.Store(local, initial), declare.Span));
                    }
                    else {
                        var initial = Expr(declare.Initializer ?? throw new Unsupported("uninitialized immutable local"));
                        _scopes.Peek().Add(declare.Name, Emit(declare.Type, new ValueOperation.Let(declare.Name, initial), declare.Span));
                    }
                    break;
                case Statement.Store store when CanonicalTypes.Data(store.Value.Type) || _nativeMemory && (store.Value.Type is ShaderType.Pointer || CanonicalTypes.Resource(store.Value.Type)):
                    var target = Place(store.Target); var stored = Expr(store.Value);
                    Add(new(null, new ValueOperation.Store(target, stored, store.MemoryAccess), store.Span)); break;
                case Statement.Evaluate { Value: Expression.Call { Type: ShaderType.Void } call } when call.Binding == CallBinding.Function && _callees.Contains(call.Function):
                    Add(new(null, Call(call), call.Span)); break;
                case Statement.Evaluate { Value: Expression.Call { Type: ShaderType.Void } builtin } when builtin.Binding == CallBinding.Builtin && ShaderBuiltinEffects.IsKnown(builtin.Function):
                    var arguments = builtin.Arguments.Select(Expr).ToArray();
                    Add(new(null, new ValueOperation.Builtin(builtin.Function, arguments, builtin.Type,
                        builtin.AtomicMemory, builtin.MemoryAccess, builtin.ImageAccess), builtin.Span)); break;
                case Statement.Barrier barrier:
                    Add(new(null, new ValueOperation.Barrier(true, barrier.Storage, barrier.Workgroup, barrier.Texture, barrier.Subgroup,
                        barrier.NativeMemory), barrier.Span)); break;
                case Statement.MemoryBarrier barrier:
                    Add(new(null, new ValueOperation.Barrier(false, barrier.Storage, barrier.Workgroup, barrier.Texture, barrier.Subgroup,
                        barrier.NativeMemory), barrier.Span)); break;
                case Statement.Evaluate evaluate: _ = Expr(evaluate.Value); break;
                case Statement.MeshStore store:
                    Add(new(null, new ValueOperation.MeshStore(store.Field, Expr(store.Index), Expr(store.Value)), store.Span)); break;
                case Statement.MeshSetOutputs counts:
                    Add(new(null, new ValueOperation.MeshSetOutputs(Expr(counts.Vertices), Expr(counts.Primitives)), counts.Span)); break;
                case Statement.TaskDispatch dispatch:
                    _current.Terminator = new ControlFlowTerminator.TaskDispatch(Expr(dispatch.Dimensions), dispatch.Payload, dispatch.Span); break;
                case Statement.Nested nested: Body(nested.Body); break;
                case Statement.If branch:
                    var condition = Expr(branch.Condition);
                    var accept = _function.Block(); var reject = _function.Block(); var merge = _function.Block();
                    _function.SelectionMerges.Add(_current.Id, merge.Id);
                    _current.Terminator = new ControlFlowTerminator.Conditional(condition, new(accept.Id), new(reject.Id));
                    _current = accept; Body(branch.Accept); Jump(merge.Id);
                    _current = reject; Body(branch.Reject); Jump(merge.Id);
                    _current = merge; break;
                case Statement.Loop loop:
                    _diagnosticScopes.Push(loop.Body.DiagnosticFilters);
                    var header = _function.Block(); var continuing = _function.Block(); var exit = _function.Block();
                    _function.Loops.Add(header.Id, new(continuing.Id, exit.Id));
                    Jump(header.Id); _breaks.Push(exit.Id); _continues.Push(continuing.Id);
                    _scopes.Push(new(StringComparer.Ordinal));
                    _current = header; Body(loop.Body, scope: false); Jump(continuing.Id);
                    _scopes.Push(new(StringComparer.Ordinal));
                    _current = continuing; Body(loop.Continuing, scope: false);
                    _diagnosticScopes.Push(loop.Continuing.DiagnosticFilters);
                    if (_current.Terminator is null) {
                        if (loop.BreakIf is null) _current.Terminator = new ControlFlowTerminator.Branch(new(header.Id));
                        else {
                            var breakIf = Expr(loop.BreakIf);
                            _current.Terminator = new ControlFlowTerminator.Conditional(breakIf, new(exit.Id), new(header.Id));
                        }
                    }
                    _diagnosticScopes.Pop(); _scopes.Pop(); _scopes.Pop();
                    _diagnosticScopes.Pop(); _continues.Pop(); _breaks.Pop(); _current = exit; break;
                case Statement.Switch selection:
                    var selector = Expr(selection.Selector); var done = _function.Block();
                    _function.SelectionMerges.Add(_current.Id, done.Id);
                    var arms = selection.Cases.Select(c => (Case: c, Block: _function.Block())).ToArray();
                    var fallback = arms.SingleOrDefault(c => c.Case.IsDefault).Block;
                    if (fallback is null) { fallback = _function.Block(); fallback.Terminator = new ControlFlowTerminator.Branch(new(done.Id)); }
                    _current.Terminator = new ControlFlowTerminator.Switch(selector,
                        arms.Where(c => c.Case.Values.Count != 0).Select(c => new ControlFlowCase(c.Case.Values, new(c.Block.Id))).ToArray(), new(fallback.Id));
                    _breaks.Push(done.Id);
                    foreach (var arm in arms) { _current = arm.Block; Body(arm.Case.Body); Jump(done.Id); }
                    _breaks.Pop(); _current = done; break;
                case Statement.Break: _current.Terminator = new ControlFlowTerminator.Branch(new(_breaks.Peek())); break;
                case Statement.Continue: _current.Terminator = new ControlFlowTerminator.Branch(new(_continues.Peek())); break;
                case Statement.Return { Value: null } returned: _current.Terminator = new ControlFlowTerminator.Return { Span = returned.Span }; break;
                case Statement.Unreachable unreachable: _current.Terminator = new ControlFlowTerminator.Unreachable(unreachable.Span); break;
                case Statement.InvocationKill kill: _current.Terminator = new ControlFlowTerminator.InvocationKill(kill.Span, kill.ExplicitTermination); break;
                case Statement.Kill kill: Add(new(null, new ValueOperation.Demote(), kill.Span)); break;
                case Statement.Return returned when returned.Value is { } value && (CanonicalTypes.Data(value.Type) || value.Type is ShaderType.Pointer || CanonicalTypes.Resource(value.Type)):
                    var returnValue = Expr(value); _current.Terminator = new ControlFlowTerminator.Return(returnValue) { Span = returned.Span }; break;
                default: throw new Unsupported(statement.GetType().Name);
            }
        }
        if (scope) _scopes.Pop();
        _diagnosticScopes.Pop();
    }
    private void Jump(int target) => _current.Terminator ??= new ControlFlowTerminator.Branch(new(target));
}
