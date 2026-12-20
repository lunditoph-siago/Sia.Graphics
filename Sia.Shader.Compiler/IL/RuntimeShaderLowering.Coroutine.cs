using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using Module = Sia.Shader.Compiler.Translation.IR.Module;
using Sia.Shader.Compiler.Legalization;
using Sia.Shader.Compiler.Metadata;
using Sia.Shader.Compiler.Model;
using Sia.Shader.Compiler.Translation.IR;
using Sia.Shader.Compiler.Translation.Legalization;

namespace Sia.Shader.Compiler.IL;

internal sealed partial class RuntimeShaderLowering
{
    private sealed record CoroutineStage(CoroutinePlan Plan, Continuation Scope, uint Binding,
        Dictionary<int, ShaderType[]> Stacks, uint PrivateWords);
    private CoroutineStage? continuation;
    private uint frameStride;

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
        uint stride = 0;
        Module Lower(int i, uint privateWords, out ShaderKernel stage)
        {
            var lowering = new RuntimeShaderLowering(pe, metadata, calls) {
                continuation = new(plan, plan.Stages[i], binding, stacks, privateWords)
            };
            stage = kernel with { Name = $"{kernel.Name}_resume_{i}", ControlFlowGraph = plan.Graph };
            var canonical = Prepare(lowering.ReadCanonical(stage, layout));
            stride = Math.Max(stride, lowering.frameStride);
            return StructuredModuleLowering.Run(canonical);
        }
        for (var i = 0; i < stages.Length; i++) {
            modules[i] = Lower(i, 0, out var stage);
            stages[i] = new(modules[i], request.Target, stage, layout, binding);
        }
        uint privateWords = 0;
        if (plan.CanBatch && stages.Skip(1).All(s => s.Bindings.SequenceEqual(stages[1].Bindings)) &&
            stages[1].Bindings.SkipLast(1).All(b => b.Space == AddressSpace.Uniform || b.Access == StorageAccess.Write) &&
            modules.Skip(1).All(m => m.Functions.Count == 1 && m.Constants.Count == 0) &&
            new RuntimeShaderLowering(pe, metadata, calls).HasDisjointWrites(kernel, layout, plan)) {
            privateWords = stride / sizeof(uint);
            for (var i = 1; i < stages.Length; i++) modules[i] = Lower(i, privateWords, out _);
        }
        var wavefront = plan.Dynamic ? new ComputeWavefrontCompilation(stages, modules, request.Target, privateWords) : null;
        return new(stages, stride, request.Target.ResourceLimits.MaxStorageBufferBindingSize, wavefront);
    }

    private CoroutineFrame BindFrame(CoroutineStage stage, Value[] arguments, Value[] locals)
    {
        var access = stage.Plan.NeedsToken || stage.Scope.Targets.Count != 0 ? StorageAccess.ReadWrite : StorageAccess.Read;
        var local = stage.PrivateWords != 0;
        var space = local ? AddressSpace.Private : AddressSpace.Storage;
        var array = new ShaderType.Array(ShaderType.U32, local ? stage.PrivateWords : null);
        var type = new ShaderType.Structure("SiaCoroutineFrame", [new("data", array)]);
        module.Structures.Add(type);
        module.Globals.Add(new("sia_frame", type, space, access, local ? null : new(0, stage.Binding)));
        var buffer = new Expression.Reference("sia_frame", new ShaderType.Pointer(type, space, access));
        var data = new Expression.Member(buffer, "data", Pointer(buffer, array));

        var vector = new ShaderType.Vector(3, ShaderType.U32);
        Expression Builtin(string name)
        {
            var parameter = "sia_" + name;
            entry.Arguments.Add(new(parameter, vector, new(Builtin: name)));
            return new Expression.Reference(parameter, vector);
        }
        var id = builtins[IntrinsicKind.GlobalInvocationId] = Builtin("global_invocation_id");
        var groups = Builtin("num_workgroups");
        static Expression Axis(Expression value, uint axis) => new Expression.Access(value, Expression.U32(axis), ShaderType.U32);
        Expression Extent(int axis) => Multiply(Axis(groups, (uint)axis), entry.WorkgroupSize[axis]);
        var index = Add(Axis(id, 0), Multiply(Extent(0), Add(Axis(id, 1), Multiply(Extent(1), Axis(id, 2)))));
        var count = Multiply(Extent(0), Multiply(Extent(1), Extent(2)));
        var fields = new Dictionary<int, (Value Slot, uint Offset)>();
        uint words = stage.Plan.NeedsToken ? 1u : 0u;
        foreach (var variable in stage.Plan.Stages.Skip(1).SelectMany(s => stage.Plan.Live[s.Entry]).Distinct().Order()) {
            var value = variable < 0 ? arguments[~variable] : locals[variable];
            fields.Add(variable, (value, words));
            words += WordCount(ValueType(value.Expression));
        }
        frameStride = checked(words * sizeof(uint));
        return new(this, stage, fields, data, index, count, words);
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
        uint stackBase)
    {
        public int Entry => stage.Scope.Entry;

        public void RestoreStack(Dictionary<int, Value[]> incoming, List<CilBlockBody> blocks)
        {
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
            foreach (var variable in stage.Plan.Live[Entry]) {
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
                owner.frameStride = Math.Max(owner.frameStride, checked(offset * sizeof(uint)));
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
