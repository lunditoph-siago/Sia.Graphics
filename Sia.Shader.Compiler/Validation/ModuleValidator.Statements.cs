using Sia.Shader.Compiler.Translation.IR;

namespace Sia.Shader.Compiler.Translation.Valid;

public static partial class ModuleValidator
{
    private sealed partial class Validator
    {
        private bool Body(Block block, bool scope = true, bool continuing = false)
        {
            DiagnosticFilters(block.DiagnosticFilters);
            if (scope) _scopes.Push(new(StringComparer.Ordinal));
            var fallsThrough = true;
            foreach (var statement in block.Statements) {
                var next = true;
                switch (statement) {
                    case Statement.Nested nested: next = Body(nested.Body, continuing: continuing); break;
                    case Statement.Declare declaration:
                        Require(declaration.Initialize || declaration.Mutable && declaration.Initializer is null,
                            "Allocation-only declaration must be mutable and have no initializer.", statement.Span);
                        Type(declaration.Type);
                        Require(declaration.Type is not ShaderType.Void && !RuntimeSized(declaration.Type) && !ContainsAtomic(declaration.Type), "Invalid local variable type.", statement.Span);
                        if (declaration.Mutable) Require(Data(declaration.Type) || declaration.Type is ShaderType.RayQuery, "Mutable local must have a constructible data type or be a ray query.", statement.Span);
                        if (declaration.Type is ShaderType.RayQuery) Require(declaration.Mutable && declaration.Initializer is null, "Ray queries require uninitialized mutable locals.", statement.Span);
                        if (declaration.Initializer is not null) Same(Expr(declaration.Initializer), declaration.Type, "Local initializer type mismatch.", statement.Span);
                        else Require(declaration.Mutable, "Immutable local needs an initializer.", statement.Span);
                        var handleResource = !declaration.Mutable && declaration.Initializer is not null && HandleResource(declaration.Initializer);
                        Require(_scopes.Peek().TryAdd(declaration.Name, new(declaration.Type, declaration.Mutable, declaration.Mutable, HandleResource: handleResource)), "Duplicate local name.", statement.Span); break;
                    case Statement.Store store:
                        Expr(store.Target); var value = Expr(store.Value); var place = Place(store.Target);
                        MemoryAccess(store.MemoryAccess, place.Space, false, store.Span);
                        if (place.Space == AddressSpace.TaskPayload) Restrict(k_Task);
                        Require(place.Place && place.Writable && !ContainsAtomic(place.Type) && place.Type is not ShaderType.RayQuery, "Store requires writable non-atomic data; ray queries cannot be copied.", statement.Span);
                        Same(value, place.Type, "Store type mismatch.", statement.Span); break;
                    case Statement.Evaluate evaluate: Expr(evaluate.Value); break;
                    case Statement.MeshStore store:
                        Restrict(k_Mesh); Type(store.Field.Type);
                        Require(store.Field.Capacity > 0 && store.Field.Binding is { Location: not null } or { Builtin: not null }, "Mesh output field needs capacity and an IO binding.", store.Span);
                        Same(Expr(store.Index), ShaderType.U32, "Mesh output index must be u32.", store.Span);
                        Same(Expr(store.Value), store.Field.Type, "Mesh output value type mismatch.", store.Span); break;
                    case Statement.MeshSetOutputs counts:
                        Restrict(k_Mesh);
                        Same(Expr(counts.Vertices), ShaderType.U32, "Mesh vertex count must be u32.", counts.Span);
                        Same(Expr(counts.Primitives), ShaderType.U32, "Mesh primitive count must be u32.", counts.Span); break;
                    case Statement.TaskDispatch dispatch:
                        Require(!continuing, "Task dispatch is forbidden in continuing.", dispatch.Span);
                        Restrict(k_Task);
                        Same(Expr(dispatch.Dimensions), new ShaderType.Vector(3, ShaderType.U32), "Task dispatch dimensions must be vec3u.", dispatch.Span);
                        Require(dispatch.Payload is null || module.Globals.Any(g => g.Name == dispatch.Payload && g.Space == AddressSpace.TaskPayload), "Task dispatch requires task-payload memory.", dispatch.Span);
                        if (dispatch.Payload is { } payload) _payloadUses[_function!.Name].Add(payload);
                        next = false; break;
                    case Statement.If branch:
                        Same(Expr(branch.Condition), ShaderType.Bool, "If condition must be boolean.", statement.Span);
                        bool accept = Body(branch.Accept, continuing: continuing), reject = Body(branch.Reject, continuing: continuing);
                        next = accept || reject; break;
                    case Statement.Loop loop:
                        Require(!continuing, "Continuing block cannot contain a loop.", statement.Span);
                        var loopTarget = new BreakTarget(true); _breaks.Push(loopTarget); _loopDepth++;
                        _scopes.Push(new(StringComparer.Ordinal)); Body(loop.Body, false);
                        _scopes.Push(new(StringComparer.Ordinal)); Body(loop.Continuing, false, true);
                        if (loop.BreakIf is not null) Same(Expr(loop.BreakIf), ShaderType.Bool, "break if condition must be boolean.", statement.Span);
                        _scopes.Pop(); _scopes.Pop(); _loopDepth--; _breaks.Pop(); next = loopTarget.Used || loop.BreakIf is not null; break;
                    case Statement.Switch selection:
                        var selector = Expr(selection.Selector);
                        Require(selector is ShaderType.Scalar && Integer(selector), "Switch selector must be an integer scalar.", statement.Span);
                        var target = new BreakTarget(false); _breaks.Push(target); var values = new HashSet<object>(); var defaults = 0; var caseFalls = false;
                        foreach (var arm in selection.Cases) {
                            if (arm.IsDefault) defaults++;
                            Require(arm.IsDefault || arm.Values.Count != 0, "Switch arm has no selectors.", statement.Span);
                            foreach (var item in arm.Values) { Same(Expr(item), selector, "Switch case type mismatch.", item.Span); Require(values.Add(item.Value), "Duplicate switch case.", item.Span); }
                            caseFalls |= Body(arm.Body, continuing: continuing);
                        }
                        _breaks.Pop(); Require(defaults == 1, "Switch needs exactly one default case.", statement.Span);
                        next = caseFalls || target.Used; break;
                    case Statement.Return ret:
                        Require(!continuing, "Return is forbidden in continuing.", statement.Span);
                        Same(ret.Value is null ? new ShaderType.Void() : Expr(ret.Value), _function!.ReturnType, "Return type mismatch.", statement.Span); next = false; break;
                    case Statement.Unreachable: next = false; break;
                    case Statement.InvocationKill: Restrict(k_Fragment); next = false; break;
                    case Statement.Break:
                        Require(_breaks.Count != 0 && (!continuing || !_breaks.Peek().Loop), "Break has no enclosing target or exits continuing.", statement.Span);
                        _breaks.Peek().Used = true; next = false; break;
                    case Statement.Continue:
                        Require(_loopDepth != 0 && !continuing, "Continue requires a loop body.", statement.Span); next = false; break;
                    case Statement.Kill: Restrict(k_Fragment); break;
                    case Statement.Barrier barrier:
                        if (barrier.NativeMemory is { } control) BarrierMemory(control, true, statement.Span);
                        else {
                            Require(barrier.Storage || barrier.Workgroup || barrier.Texture || barrier.Subgroup, "Empty barrier.", statement.Span);
                            Require(!barrier.Subgroup || !(barrier.Storage || barrier.Workgroup || barrier.Texture), "Mixed subgroup/workgroup execution barriers require explicit native operands.", statement.Span);
                            Restrict(k_WorkgroupStages);
                        }
                        break;
                    case Statement.MemoryBarrier barrier:
                        if (barrier.NativeMemory is { } memory) BarrierMemory(memory, false, statement.Span);
                        else {
                            Require(barrier.Storage || barrier.Workgroup || barrier.Texture || barrier.Subgroup, "Empty memory barrier.", statement.Span);
                            Require(!barrier.Subgroup || !(barrier.Storage || barrier.Workgroup || barrier.Texture), "Mixed subgroup/workgroup memory scopes require explicit native operands.", statement.Span);
                            if (!barrier.Subgroup) Restrict(k_WorkgroupStages);
                        }
                        break;
                    default: throw Error("Unknown statement variant.", statement.Span);
                }
                fallsThrough &= next;
            }
            if (scope) _scopes.Pop(); return fallsThrough;
        }
    }
}
