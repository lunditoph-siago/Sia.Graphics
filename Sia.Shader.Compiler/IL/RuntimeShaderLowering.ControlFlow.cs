using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using Sia.Shader.Compiler.Metadata;
using Sia.Shader.Compiler.Translation.IR;
using Sia.Shader.Compiler.Translation.IR.ControlFlow;

namespace Sia.Shader.Compiler.IL;

internal sealed partial class RuntimeShaderLowering
{
    private sealed record CilEdge(int Target, Expression[] Arguments);
    private abstract record CilTerminator
    {
        public sealed record Jump(CilEdge Edge) : CilTerminator;
        public sealed record Conditional(Expression Condition, CilEdge True, CilEdge False) : CilTerminator;
        public sealed record Switch(Expression Selector, CilEdge[] Cases, CilEdge Default) : CilTerminator;
        public sealed record Return(Expression? Value) : CilTerminator;
    }

    private sealed record CilBlockBody(int Id, Block Body, CilTerminator Terminator);
    private sealed record CilFunctionBody(ShaderFunction Signature, Dictionary<int, Value[]> Incoming, List<CilBlockBody> Blocks);
    private readonly List<CilFunctionBody> _cilFunctions = [];
    private Expression? _entryResult;

    private void Function(ShaderFunction function, int token, Value[] arguments, CilControlFlowGraph? inputGraph = null,
        Expression? returnOverride = null, GenericContext? context = null)
    {
        var method = metadata.GetMethodDefinition((MethodDefinitionHandle)MetadataTokens.EntityHandle(token));
        var runtimeAsync = (method.ImplAttributes & MethodImplAttributes.Async) != 0;
        if (runtimeAsync && function.Stage != ShaderStage.Compute)
            throw Error(0, "Only compute entry points can be async.");
        var nativeBody = pe.GetMethodBody(method.RelativeVirtualAddress);
        if (nativeBody.ExceptionRegions.Length != 0) throw Error(0, "Exception regions are not supported.");
        var graph = inputGraph ?? CilControlFlowGraph.Decode(nativeBody.GetILBytes() ?? throw Error(0, "Method has no CIL."));
        arguments = arguments.Select(argument => {
            if (argument.Place) return argument;
            var slot = Place(Name("argument"), argument.Expression.Type);
            function.Body.Statements.Add(new Statement.Declare(slot.Name, argument.Expression.Type, argument.Expression) { Initialize = !CanonicalTypes.Resource(argument.Expression.Type) });
            return new Value(slot, true, true);
        }).ToArray();
        var locals = nativeBody.LocalSignature.IsNil ? [] :
            metadata.GetStandaloneSignature(nativeBody.LocalSignature).DecodeLocalSignature(new KernelTypeProvider(), context).Select(Type).ToArray();
        var localValues = locals.Select(type => new Value(Place(Name("local"), type), true)).ToArray();
        var referenceTypes = new Dictionary<int, ShaderType.Pointer>();
        void StoreLocal(int index, Value value, Block output, int offset)
        {
            var slot = (Expression.Reference)localValues[index].Expression;
            if (locals[index] is ShaderType.Pointer declared) {
                var address = value.Place ? Address(value.Expression) : value.Expression;
                if (address.Type is not ShaderType.Pointer pointer
                    || (pointer.Base is ShaderType.Atomic atomic ? atomic.Component : pointer.Base) != declared.Base)
                    throw Error(offset, "By-reference local requires a compatible address.");
                if (referenceTypes.TryGetValue(index, out var previous) && previous != pointer)
                    throw Error(offset, "By-reference local assignments must keep the same address space and access.");
                referenceTypes[index] = pointer;
                slot = slot with { Type = new ShaderType.Pointer(pointer, AddressSpace.Function) };
                localValues[index] = new(slot, true);
                Store(slot, address, output);
            }
            else Store(slot, Read(value, output), output);
        }
        var byOffset = graph.Blocks.ToDictionary(b => b.StartOffset);
        var frame = function == _entry && _continuation is not null
            ? BindFrame(_continuation, arguments, localValues) : null;
        var start = frame?.Entry ?? 0;
        var incoming = new Dictionary<int, Value[]> { [start] = [] };
        ILookup<int, int>? predecessors = null;
        Value[][]? outgoing = null;
        var queue = new Queue<int>(); queue.Enqueue(start);
        var blocks = new List<CilBlockBody>();
        frame?.RestoreStack(incoming, blocks, queue);
        var deferred = 0;
        while (queue.TryDequeue(out var id)) {
            var inputs = incoming[id];
            if (inputs.Length != 0 && id != start && outgoing != null) {
                // Later arguments can branch while a literal IO location remains on the stack.
                // Wait at most one queue pass for all parents. Cycles retain their stack parameters.
                predecessors ??= graph.Blocks.SelectMany(b => b.Successors.Select(target => (target, b.Id)))
                    .ToLookup(edge => edge.target, edge => edge.Id);
                var parents = predecessors[id];
                var source = parents.FirstOrDefault(-1);
                if (source >= 0 && parents.All(parent => outgoing[parent] != null)) {
                    var first = outgoing[source];
                    inputs = inputs.Select((parameter, i) => first[i].Expression is Expression.Literal { Value: int }
                        && parents.All(parent => outgoing[parent][i] == first[i]) ? first[i] : parameter).ToArray();
                }
                else if (source >= 0 && deferred < queue.Count) {
                    deferred++;
                    queue.Enqueue(id);
                    continue;
                }
            }
            deferred = 0;
            var stack = new Stack<Value>(inputs);
            var native = graph.Blocks[id];
            var output = new Block();
            Value[]? edgeValues = null;
            CilEdge Edge(int target)
            {
                if (edgeValues is null) {
                    var values = stack.Reverse().ToArray();
                    if (values.Any(v => v.Place ? frame is not null : v.Expression.Type is ShaderType.Pointer))
                        throw Error(native.StartOffset, "Pointer values across CIL stack edges require address provenance lowering.");
                    if (values.Length != 0) {
                        outgoing ??= new Value[graph.Blocks.Count][];
                        outgoing[id] = values;
                    }
                    // A conditional argument may leave the receiver on the stack. Preserve the
                    // original place only when every incoming edge refers to that same place.
                    edgeValues = values.Select(v => v.Place ? v : Snapshot(Read(v, output), output)).ToArray();
                }
                if (!incoming.TryGetValue(target, out var parameters)) {
                    parameters = edgeValues.Select(v => v.Place ? v : new Value(new Expression.Reference(Name("stack"), v.Expression.Type))).ToArray();
                    incoming.Add(target, parameters); queue.Enqueue(target);
                }
                if (parameters.Length != edgeValues.Length) throw Error(native.StartOffset, "CIL evaluation stack edge mismatch.");
                var operands = new List<Expression>(parameters.Length);
                for (var i = 0; i < parameters.Length; ++i) {
                    if (parameters[i].Place || edgeValues[i].Place) {
                        if (parameters[i] != edgeValues[i]) throw Error(native.StartOffset, "Distinct addresses cannot merge on the CIL evaluation stack.");
                    }
                    else operands.Add(Convert(edgeValues[i].Expression, parameters[i].Expression.Type, true));
                }
                return new(target, operands.ToArray());
            }
            CilTerminator? terminator = null;
            for (var index = 0; index < native.Instructions.Count; index++) {
                var instruction = native.Instructions[index];
                if (runtimeAsync && instruction.OpCode == OpCodes.Call && TryAwaitBarrier(native, index, output)) {
                    index++;
                    _hasAwait = true;
                    continue;
                }
                var op = instruction.OpCode.Name!; var at = instruction.Offset;
                if (op is "br" or "br.s") {
                    var edge = Edge(byOffset[instruction.Operand.GetInt32(at)].Id);
                    terminator = new CilTerminator.Jump(edge);
                    break;
                }
                if (op == "switch") {
                    var selector = Convert(Read(stack.Pop(), output), ShaderType.I32, true);
                    var edges = instruction.Operand.GetSwitchTargets(at).Select(t => Edge(byOffset[t].Id)).ToArray();
                    var fallback = Edge(byOffset[instruction.EndOffset].Id);
                    terminator = new CilTerminator.Switch(selector, edges, fallback);
                    break;
                }
                if (instruction.OpCode.FlowControl == System.Reflection.Emit.FlowControl.Cond_Branch) {
                    var condition = Branch(instruction, stack, output);
                    var yes = Edge(byOffset[instruction.Operand.GetInt32(at)].Id);
                    var no = Edge(byOffset[instruction.EndOffset].Id);
                    terminator = new CilTerminator.Conditional(condition, yes, no);
                    break;
                }
                if (op == "ret") {
                    if (frame?.Resume(at) is { } resume) {
                        terminator = resume;
                        break;
                    }
                    frame?.Save(at, stack, output);
                    var value = returnOverride ?? (function.ReturnType is ShaderType.Void ? null : Convert(Read(stack.Pop(), output), function.ReturnType, true));
                    terminator = new CilTerminator.Return(value);
                    break;
                }
                if (op is "call" or "callvirt" or "newobj") {
                    Call(instruction, stack, output, method, context);
                    continue;
                }
                Instruction(instruction, stack, arguments, localValues, output, StoreLocal);
            }
            if (terminator is null && native.Successors.Count == 1) {
                terminator = new CilTerminator.Jump(Edge(native.Successors[0]));
            }
            if (terminator is null) {
                throw Error(native.StartOffset, "CIL block has no terminator.");
            }
            blocks.Add(new(id, output, terminator));
        }
        frame?.EndLoop(incoming, blocks);
        foreach (var local in localValues) {
            var slot = (Expression.Reference)local.Expression;
            var type = ValueType(slot);
            function.Body.Statements.Add(new Statement.Declare(slot.Name, type, null) {
                Initialize = type is not ShaderType.Pointer && !CanonicalTypes.Resource(type)
            });
        }
        frame?.Restore(function.Body);
        _cilFunctions.Add(new(function, incoming, blocks));
    }
}
