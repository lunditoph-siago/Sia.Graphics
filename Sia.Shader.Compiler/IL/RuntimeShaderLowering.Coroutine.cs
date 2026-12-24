using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using Module = Sia.Shader.Compiler.Translation.IR.Module;
using Sia.Shader.Compiler.Legalization;
using Sia.Shader.Compiler.Metadata;
using Sia.Shader.Compiler.Model;
using Sia.Shader.Compiler.Translation;
using Sia.Shader.Compiler.Translation.IR;
using Sia.Shader.Compiler.Translation.Legalization;

namespace Sia.Shader.Compiler.IL;

internal sealed partial class RuntimeShaderLowering
{
    private sealed record CoroutineStage(CoroutinePlan Plan, Continuation Scope, uint Binding,
        Dictionary<int, ShaderType[]> Stacks, uint PrivateWords, bool Reconnect);
    private CoroutineStage? _continuation;
    private uint _frameStride;
    private uint _liveWord;

    internal static ComputeCoroutineCompilation CompileCoroutine(ShaderCompilationRequest request,
        ShaderKernel kernel, KernelAbiLayout layout)
    {
        using var stream = new MemoryStream(request.AssemblyImage.ToArray(), writable: false);
        using var pe = new PEReader(stream, PEStreamOptions.PrefetchEntireImage);
        using var intrinsics = IntrinsicCatalog.Open(request.IntrinsicImage);
        var metadata = pe.GetMetadataReader();
        var method = metadata.GetMethodDefinition((MethodDefinitionHandle)MetadataTokens.EntityHandle(kernel.MetadataToken));
        if ((method.ImplAttributes & MethodImplAttributes.Async) == 0)
            throw Error(0, "A coroutine requires an async compute entry point with runtime-async=on.");
        if (kernel.Parameters.Any(static p => p.Kind == KernelParameterKind.WorkgroupMemory))
            throw Error(0, "Workgroup memory cannot persist across dispatches.");

        var calls = new CilCallResolver(metadata, intrinsics);
        var plan = SplitCoroutine(kernel, calls);
        var binding = (uint)(kernel.Parameters.Count(static p => p.IsResource) + (layout.PackedParameters.HasValue ? 1 : 0));
        var stages = new ComputeShaderCompilation[plan.Stages.Length];
        var modules = new Module[stages.Length];
        var stacks = new Dictionary<int, ShaderType[]> { [0] = [] };
        uint stride = 0, liveWord = 0;
        Module Lower(int i, uint privateWords, out ShaderKernel stage, bool reconnect = false)
        {
            var lowering = new RuntimeShaderLowering(pe, metadata, calls) {
                _continuation = new(plan, plan.Stages[i], binding, stacks, privateWords, reconnect)
            };
            stage = kernel with { Name = $"{kernel.Name}_resume_{i}", ControlFlowGraph = plan.Graph };
            var canonical = Prepare(lowering.ReadCanonical(stage, layout));
            stride = Math.Max(stride, lowering._frameStride);
            var module = StructuredModuleLowering.Run(canonical);
            if (reconnect) liveWord = lowering._liveWord;
            return module;
        }
        for (var i = 0; i < stages.Length; i++) {
            modules[i] = Lower(i, 0, out var stage);
            stages[i] = new(modules[i], request.Target, stage, layout, binding);
        }
        uint privateWords = 0;
        var fused = false;
        WavefrontEntryRange entryRange = default;
        if (plan.CanBatch && stages.Skip(1).All(s => s.Bindings.SequenceEqual(stages[1].Bindings)) &&
            stages[1].Bindings.SkipLast(1).All(b => b.Space == AddressSpace.Uniform || b.Access == StorageAccess.Write) &&
            modules.Skip(1).All(m => m.Functions.Count == 1 && m.Constants.Count == 0) &&
            new RuntimeShaderLowering(pe, metadata, calls).HasDisjointWrites(kernel, layout, plan, out entryRange)) {
            privateWords = stride / sizeof(uint) - RematerializeInvocationAxes(plan, calls);
            modules[0] = Lower(0, privateWords, out _);
            Module? resumed = null;
            if (stacks.Values.All(static s => s.Length == 0) && IsAcyclic(plan.Graph)) {
                try {
                    resumed = Lower(1, privateWords, out _, reconnect: true);
                }
                catch (Exception e) when (e is InvalidDataException or NotSupportedException or ShaderException) {
                    resumed = null;
                }
            }
            fused = resumed is not null;
            for (var i = 1; i < stages.Length; i++) modules[i] = resumed ?? Lower(i, privateWords, out _);
        }
        var wavefront = plan.Dynamic
            ? new ComputeWavefrontCompilation(stages, modules, request.Target, privateWords, fused, liveWord, stride, entryRange)
            : null;
        return new(stages, stride, request.Target.ResourceLimits.MaxStorageBufferBindingSize, wavefront);
    }

    private CoroutineFrame BindFrame(CoroutineStage stage, Value[] arguments, Value[] locals)
    {
        var access = stage.Plan.NeedsToken || stage.Scope.Targets.Count != 0 ? StorageAccess.ReadWrite : StorageAccess.Read;
        var local = stage.PrivateWords != 0;
        var space = local ? AddressSpace.Private : AddressSpace.Storage;
        var array = new ShaderType.Array(ShaderType.U32, local ? stage.PrivateWords : null);
        var type = new ShaderType.Structure("SiaCoroutineFrame", [new("data", array)]);
        _module.Structures.Add(type);
        _module.Globals.Add(new("sia_frame", type, space, access, local ? null : new(0, stage.Binding)));
        var buffer = new Expression.Reference("sia_frame", new ShaderType.Pointer(type, space, access));
        var data = new Expression.Member(buffer, "data", Pointer(buffer, array));

        var vector = new ShaderType.Vector(3, ShaderType.U32);
        Expression Builtin(string name)
        {
            var parameter = "sia_" + name;
            _entry.Arguments.Add(new(parameter, vector, new(Builtin: name)));
            return new Expression.Reference(parameter, vector);
        }
        var id = _builtins[IntrinsicKind.GlobalInvocationId] = Builtin("global_invocation_id");
        var groups = Builtin("num_workgroups");
        static Expression Axis(Expression value, uint axis) => new Expression.Access(value, Expression.U32(axis), ShaderType.U32);
        Expression Extent(int axis) => Multiply(Axis(groups, (uint)axis), _entry.WorkgroupSize[axis]);
        var index = Add(Axis(id, 0), Multiply(Extent(0), Add(Axis(id, 1), Multiply(Extent(1), Axis(id, 2)))));
        var count = Multiply(Extent(0), Multiply(Extent(1), Extent(2)));
        var fields = new Dictionary<int, (Value Slot, uint Offset)>();
        var words = stage.Plan.NeedsToken ? 1u : 0u;
        foreach (var variable in stage.Plan.Stages.Skip(1).SelectMany(s => stage.Plan.Live[s.Entry]).Distinct().Order()) {
            var value = variable < 0 ? arguments[~variable] : locals[variable];
            fields.Add(variable, (value, words));
            words += WordCount(ValueType(value.Expression));
        }
        _frameStride = checked(words * sizeof(uint));
        return new(this, stage, fields, data, index, count, words, locals);
    }

    private static uint WordCount(ShaderType type) => type switch {
        ShaderType.Scalar => 1u,
        ShaderType.Vector v => (uint)v.Size,
        ShaderType.Matrix m => (uint)(m.Rows * m.Columns),
        _ => throw Error(0, "Only scalar, vector and matrix values can cross a suspension.")
    };

    private static Expression Add(Expression left, Expression right) => new Expression.Binary("+", left, right, ShaderType.U32);
    private static Expression Multiply(Expression left, Expression right) =>
        right is Expression.Literal { Value: 1u } ? left : new Expression.Binary("*", left, right, ShaderType.U32);

    private sealed class CoroutineFrame(RuntimeShaderLowering owner, CoroutineStage stage,
        Dictionary<int, (Value Slot, uint Offset)> fields, Expression data, Expression index, Expression count,
        uint stackBase, Value[] locals)
    {
        public int Entry => stage.Scope.Entry;

        private const int k_Header = -2, k_Dispatch = -3, k_Exit = -4, k_Finish = -5, k_Suspend = -6, k_Advance = -7;
        private sealed record DirectLoop(CilBlockBody Guard, CilBlockBody? Selector, HashSet<int> Waits);

        private DirectLoop? MatchLoop(Dictionary<int, Value[]> incoming, List<CilBlockBody> blocks, CilBlockBody finish)
        {
            var plan = stage.Plan;
            var graph = plan.Graph.Blocks;
            var waits = blocks.Where(static b => b.Terminator is CilTerminator.Jump { Edge.Target: k_Advance })
                .Select(static b => b.Id).ToHashSet();
            if (waits.Count != plan.Resumes.Count || waits.Count != plan.Stages.Length - 1 ||
                waits.Any(id => graph[id].Instructions.Count != 1) || plan.Resumes.ContainsValue(finish.Id)) return null;

            bool Pure(CilInstruction op) => op.OpCode.Name switch {
                "ldloc" or "ldloc.s" or "ldloc.0" or "ldloc.1" or "ldloc.2" or "ldloc.3" =>
                    (plan.InvocationAxes.ContainsKey(op.VariableIndex) ||
                     plan.Stages.Skip(1).All(s => plan.Live[s.Entry].Contains(op.VariableIndex))) &&
                    ValueType(locals[op.VariableIndex].Expression) is ShaderType.Scalar { Kind: ScalarKind.Uint or ScalarKind.Sint },
                "and" or "or" or "xor" or "ceq" or "clt" or "clt.un" or "cgt" or "cgt.un" => true,
                var name => name!.StartsWith("ldc.i4", StringComparison.Ordinal)
            };

            CilBlockBody? Parent(int target)
            {
                if (target == 0 || incoming[target].Length != 0 || plan.Resumes.ContainsValue(target)) return null;
                if (graph.Where(b => b.Successors.Contains(target)).Take(2).ToArray() is not [var parent] ||
                    !incoming.TryGetValue(parent.Id, out var args) || args.Length != 0 ||
                    !parent.Instructions.SkipLast(1).All(Pure)) return null;
                return blocks.Find(b => b.Id == parent.Id && b.Terminator is CilTerminator.Conditional);
            }

            var root = waits.First();
            CilBlockBody? selector = null;
            if (waits.Count == 2) {
                selector = Parent(root);
                if (selector?.Terminator is not CilTerminator.Conditional branch ||
                    !waits.SetEquals([branch.True.Target, branch.False.Target]) ||
                    waits.Any(id => Parent(id) != selector)) return null;
                root = selector.Id;
            }
            var guard = Parent(root);
            return guard?.Terminator is CilTerminator.Conditional test &&
                test.True.Target == root && test.False.Target == finish.Id
                ? new(guard, selector, waits) : null;
        }

        public void EndLoop(Dictionary<int, Value[]> incoming, List<CilBlockBody> blocks)
        {
            if (!stage.Reconnect) return;
            var plan = stage.Plan;
            var exits = blocks.Where(static b => b.Terminator is CilTerminator.Return).Take(2).ToArray();
            var finish = exits.Length == 1 && incoming[exits[0].Id].Length == 0 ? exits[0] : null;
            var loop = finish is null ? null : MatchLoop(incoming, blocks, finish);
            var budget = new Expression.Reference("sia_remaining", ShaderType.U32);
            var initial = new Expression.Reference("sia_budget", new ShaderType.Pointer(ShaderType.U32, AddressSpace.Private));
            var limit = new Expression.Load(initial);
            var remaining = new Expression.Binary("-", budget, Expression.U32(1), ShaderType.U32);
            var header = new Block();
            var first = new CilEdge(Entry, []);
            CilTerminator dispatch = new CilTerminator.Jump(first);
            Expression saved, running;
            owner._module.Globals.Add(new(initial.Name, ShaderType.U32, AddressSpace.Private, Initializer: Expression.U32(1)));
            if (finish is not null && loop is not null) {
                if (plan.Graph.Blocks[loop.Guard.Id].Instructions is [var load, var branch] &&
                    branch.OpCode.Name is "brtrue" or "brtrue.s" && load.OpCode.Name!.StartsWith("ldloc", StringComparison.Ordinal) &&
                    fields.TryGetValue(load.VariableIndex, out var field))
                    owner._liveWord = field.Offset;
                running = ((CilTerminator.Conditional)loop.Guard.Terminator).Condition;
                header.Statements.AddRange(loop.Guard.Body.Statements);
                saved = Expression.U32(1);
                if (loop.Selector?.Terminator is CilTerminator.Conditional selector) {
                    int Target(CilEdge edge) => plan.Resumes[plan.Graph.Blocks[edge.Target].Instructions[0].Offset];
                    var yes = Target(selector.True);
                    var no = Target(selector.False);
                    header.Statements.AddRange(loop.Selector.Body.Statements);
                    dispatch = new CilTerminator.Conditional(selector.Condition, new(yes, []), new(no, []));
                    saved = new Expression.Select(selector.Condition, Expression.U32(plan.Token(yes)), Expression.U32(plan.Token(no)));
                }
                blocks.RemoveAll(b => loop.Waits.Contains(b.Id) || b == loop.Guard || b == loop.Selector || b == finish);
                if (blocks.Any(b => plan.Graph.Blocks[b.Id].Successors.Contains(finish.Id)))
                    blocks.Add(new(finish.Id, new(), new CilTerminator.Jump(new(k_Exit, [Expression.Bool(false)]))));
                incoming[k_Header] = [new(budget)];
                blocks.Add(new(loop.Guard.Id, new(), new CilTerminator.Jump(new(k_Header, [remaining]))));
            }
            else {
                var token = new Expression.Reference("sia_token", ShaderType.U32);
                var next = new Expression.Reference("sia_next", ShaderType.U32);
                saved = token;
                running = Truth(token);
                if (plan.Stages.Length == 3) {
                    var condition = new Expression.Binary("==", token, Expression.U32(1), ShaderType.Bool);
                    dispatch = new CilTerminator.Conditional(condition, first, new(plan.Stages[2].Entry, []));
                }
                if (finish is not null)
                    blocks[blocks.IndexOf(finish)] = new(finish.Id, new(), new CilTerminator.Jump(new(k_Advance, [Expression.U32(0)])));
                incoming[k_Header] = [new(budget), new(token)];
                incoming[k_Advance] = [new(next)];
                blocks.Add(new(k_Advance, new(), new CilTerminator.Jump(new(k_Header, [remaining, next]))));
            }

            Expression[] args = loop is null ? [limit, new Expression.Load(Word(0))] : [limit];
            incoming[-1] = [];
            blocks.Insert(0, new(-1, new(), new CilTerminator.Jump(new(k_Header, args))));
            incoming[k_Dispatch] = [];
            var active = new Expression.Binary("&", Truth(budget), running, ShaderType.Bool);
            blocks.Add(new(k_Header, header, new CilTerminator.Conditional(active, new(k_Dispatch, []), new(k_Exit, [running]))));
            blocks.Add(new(k_Dispatch, new(), dispatch));

            var spill = new Block();
            foreach (var (slot, offset) in fields.Values) Store(owner.Read(slot, spill), offset, spill);
            owner.Store(Word(0), saved, spill);
            var save = new Expression.Reference("sia_save", ShaderType.Bool);
            incoming[k_Exit] = [new(save)];
            if (finish is not null) {
                incoming[k_Finish] = [];
                incoming[k_Suspend] = [];
                blocks.Add(new(k_Exit, new(), new CilTerminator.Conditional(save, new(k_Suspend, []), new(k_Finish, []))));
                blocks.Add(finish with { Id = k_Finish });
                blocks.Add(new(k_Suspend, spill, new CilTerminator.Return(null)));
            }
            else blocks.Add(new(k_Exit, spill, new CilTerminator.Return(null)));
        }

        public CilTerminator? Resume(int at)
        {
            if (!stage.Reconnect || !stage.Plan.Resumes.TryGetValue(at, out var next)) return null;
            return new CilTerminator.Jump(new(k_Advance, [Expression.U32(stage.Plan.Token(next))]));
        }

        public void RestoreStack(Dictionary<int, Value[]> incoming, List<CilBlockBody> blocks, Queue<int> queue)
        {
            if (stage.Reconnect) {
                if (stage.Plan.Stages.Length == 3) {
                    var second = stage.Plan.Stages[2].Entry;
                    incoming[second] = [];
                    queue.Enqueue(second);
                }
                return;
            }
            var types = stage.Stacks[Entry];
            if (types.Length == 0) return;
            var values = new Expression[types.Length];
            var offset = stackBase;
            for (var i = 0; i < types.Length; i++) {
                values[i] = Load(types[i], offset);
                offset += WordCount(types[i]);
            }
            incoming[-1] = [];
            incoming[Entry] = types.Select(t => new Value(new Expression.Reference(owner.Name("stack"), t))).ToArray();
            blocks.Add(new(-1, new(), new CilTerminator.Jump(new(Entry, values))));
        }

        private Expression Word(uint offset)
        {
            var address = stage.PrivateWords != 0 ? Expression.U32(offset)
                : offset == 0 ? index : Add(index, Multiply(count, Expression.U32(offset)));
            return new Expression.Access(data, address, Pointer(data, ShaderType.U32));
        }

        public void Restore(Block body)
        {
            if (Entry == 0) return;
            if (stage.PrivateWords == 0 && stage.Plan.NeedsToken) {
                var inactive = new Expression.Binary("!=", new Expression.Load(Word(0)), Expression.U32(stage.Plan.Token(Entry)), ShaderType.Bool);
                body.Statements.Add(new Statement.If(inactive, new() { Statements = { new Statement.Return() } }, new()));
            }
            foreach (var (variable, axis) in stage.Plan.InvocationAxes) {
                var id = owner._builtins[IntrinsicKind.GlobalInvocationId];
                owner.Store(locals[variable].Expression, new Expression.Access(id, Expression.U32(axis), ShaderType.U32), body);
            }
            IEnumerable<int> live = stage.Reconnect ? fields.Keys : stage.Plan.Live[Entry];
            foreach (var variable in live) {
                var (slot, offset) = fields[variable];
                owner.Store(slot.Expression, Load(ValueType(slot.Expression), offset), body);
            }
        }

        public void Save(int at, Stack<Value> stack, Block body)
        {
            var suspended = stage.Plan.Resumes.TryGetValue(at, out var next);
            if (suspended) {
                var values = stack.Reverse().ToArray();
                var types = values.Select(v => v.Expression.Type).ToArray();
                if (!stage.Stacks.TryAdd(next, types) && !stage.Stacks[next].SequenceEqual(types))
                    throw Error(at, "Inconsistent evaluation stack types at suspension.");
                var offset = stackBase;
                foreach (var value in values) {
                    if (value.Place) throw Error(at, "Cannot suspend with an address on the evaluation stack.");
                    Store(value.Expression, offset, body);
                    offset += WordCount(value.Expression.Type);
                }
                owner._frameStride = Math.Max(owner._frameStride, checked(offset * sizeof(uint)));
                foreach (var variable in stage.Plan.Live[next]) {
                    if (Entry != 0 && !stage.Scope.Writes.Contains(variable)) continue;
                    var (slot, fieldOffset) = fields[variable];
                    Store(owner.Read(slot, body), fieldOffset, body);
                }
            }
            else if (stack.Count != 0) throw Error(at, "A coroutine return requires an empty evaluation stack.");
            if (stage.Plan.NeedsToken)
                owner.Store(Word(0), Expression.U32(suspended ? stage.Plan.Token(next) : uint.MaxValue), body);
        }

        private Expression Load(ShaderType type, uint offset)
        {
            if (type is ShaderType.Scalar) return Convert(new Expression.Load(Word(offset)), type, true);
            var (width, element, stride) = Shape(type);
            var parts = new Expression[width];
            for (var i = 0; i < width; i++) parts[i] = Load(element, offset + (uint)i * stride);
            return new Expression.Construct(type, parts);
        }

        private void Store(Expression value, uint offset, Block body)
        {
            if (value.Type is ShaderType.Scalar) {
                owner.Store(Word(offset), value, body);
                return;
            }
            var (width, element, stride) = Shape(value.Type);
            for (uint i = 0; i < width; i++)
                Store(new Expression.Access(value, Expression.U32(i), element), offset + i * stride, body);
        }

        private static (int Width, ShaderType Element, uint Stride) Shape(ShaderType type) => type switch {
            ShaderType.Vector v => (v.Size, v.Component, 1u),
            ShaderType.Matrix m => (m.Columns, new ShaderType.Vector(m.Rows, m.Component), (uint)m.Rows),
            _ => throw Error(0, "Unsupported frame field.")
        };
    }
}
