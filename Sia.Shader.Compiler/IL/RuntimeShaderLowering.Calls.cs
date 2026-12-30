using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using Sia.Shader.Compiler.Diagnostics;
using Sia.Shader.Compiler.Metadata;
using Sia.Shader.Compiler.Translation.IR;

namespace Sia.Shader.Compiler.IL;

internal sealed partial class RuntimeShaderLowering
{
    private bool TryAwaitBarrier(CilBasicBlock block, int index, Block body)
    {
        var instruction = block.Instructions[index];
        var call = calls.Resolve(instruction.Operand.GetInt32(instruction.Offset));
        if (call.Intrinsic is not (IntrinsicKind.BarrierAsync or IntrinsicKind.StorageBarrierAsync)) {
            if (call.DeclaringType is "System.Runtime.CompilerServices.AsyncHelpers"
                or "System.Threading.Tasks.Task" or "System.Threading.Tasks.ValueTask")
                throw Error(instruction.Offset, "Async kernels can only await GPU intrinsics directly.");
            if (call.Intrinsic == IntrinsicKind.SuspendAsync)
                throw Error(instruction.Offset, "Compile a suspending kernel with CompileCoroutine.");
            return false;
        }

        ValidateAwait(block, index, call, calls);
        body.Statements.Add(new Statement.Barrier(
            Storage: call.Intrinsic == IntrinsicKind.StorageBarrierAsync,
            Workgroup: call.Intrinsic == IntrinsicKind.BarrierAsync));
        return true;
    }

    private static void ValidateAwait(CilBasicBlock block, int index, ResolvedCall call, CilCallResolver calls)
    {
        if (call.IsInstance || call.ParameterCount != 0 || call.Signature.GenericParameterCount != 0
            || call.Signature.ReturnType is not { Name: "System.Threading.Tasks.ValueTask", IsByReference: false }
            || index + 1 >= block.Instructions.Count || !IsAwait(block.Instructions[index + 1]))
            throw Error(block.Instructions[index].Offset, "A GPU intrinsic must be awaited directly in the same basic block.");

        bool IsAwait(CilInstruction next) => next.OpCode == OpCodes.Call
            && calls.Resolve(next.Operand.GetInt32(next.Offset)) is {
                DeclaringType: "System.Runtime.CompilerServices.AsyncHelpers", Name: "Await",
                IsInstance: false, ReturnsVoid: true, Signature.GenericParameterCount: 0,
                Signature.ParameterTypes: [{ Name: "System.Threading.Tasks.ValueTask", IsByReference: false }]
            };
    }

    private void Call(CilInstruction instruction, Stack<Value> stack, Block body, MethodDefinition caller, GenericContext? context)
    {
        var at = instruction.Offset;
        var call = calls.Resolve(instruction.Operand.GetInt32(at), context);
        if (call.Intrinsic is IntrinsicKind.BarrierAsync or IntrinsicKind.StorageBarrierAsync or IntrinsicKind.SuspendAsync)
            throw Error(at, "An async GPU intrinsic requires a direct await in an async compute entry point.");
        var args = new Value[call.ParameterCount];
        for (var a = args.Length - 1; a >= 0; a--) args[a] = stack.Pop();
        var receiver = call.IsInstance && instruction.OpCode.Name != "newobj" ? stack.Pop() : null;
        void Push(Expression value) => stack.Push(Snapshot(value, body));
        if (call.DeclaringType == MetadataNames.k_UInt3Name && call.Name.StartsWith("get_", StringComparison.Ordinal)) {
            var vector = Read(receiver ?? throw Error(at, "Missing vector receiver."), body);
            uint component = call.Name switch { "get_X" => 0, "get_Y" => 1, "get_Z" => 2, _ => throw Error(at, "Invalid UInt3 component.") };
            Push(new Expression.Access(vector, Expression.U32(component), ShaderType.U32)); return;
        }
        if (call.Intrinsic is IntrinsicKind.GlobalInvocationId or IntrinsicKind.LocalInvocationId or IntrinsicKind.WorkGroupId
            or IntrinsicKind.VertexIndex or IntrinsicKind.InstanceIndex or IntrinsicKind.GetFragmentPosition) {
            if (call.Intrinsic is IntrinsicKind.VertexIndex or IntrinsicKind.InstanceIndex && _entry.Stage != ShaderStage.Vertex
                || call.Intrinsic == IntrinsicKind.GetFragmentPosition && _entry.Stage != ShaderStage.Fragment)
                throw Error(at, $"{call.Intrinsic} is unavailable in the {_entry.Stage} stage.");
            var component = call.Intrinsic == IntrinsicKind.GetFragmentPosition ? ConstantIndex(Read(args[0], body), at) : 0;
            if (component > 3) throw Error(at, "Fragment position component must be between 0 and 3.");
            if (!_builtins.TryGetValue(call.Intrinsic.Value, out var expression)) {
                var name = call.Intrinsic.Value switch {
                    IntrinsicKind.GlobalInvocationId => "global_invocation_id",
                    IntrinsicKind.LocalInvocationId => "local_invocation_id",
                    IntrinsicKind.WorkGroupId => "workgroup_id",
                    IntrinsicKind.VertexIndex => "vertex_index",
                    IntrinsicKind.InstanceIndex => "instance_index",
                    _ => "position"
                };
                ShaderType type = call.Intrinsic.Value switch {
                    IntrinsicKind.VertexIndex or IntrinsicKind.InstanceIndex => ShaderType.U32,
                    IntrinsicKind.GetFragmentPosition => new ShaderType.Vector(4, ShaderType.F32),
                    _ => new ShaderType.Vector(3, ShaderType.U32)
                };
                var parameter = "sia_" + name;
                _entry.Arguments.Add(new(parameter, type, new(Builtin: name)));
                expression = new Expression.Reference(parameter, type); _builtins.Add(call.Intrinsic.Value, expression);
            }
            Push(call.Intrinsic == IntrinsicKind.GetFragmentPosition
                ? new Expression.Access(expression, Expression.U32(component), ShaderType.F32) : expression); return;
        }
        if (call.Intrinsic == IntrinsicKind.Barrier) { body.Statements.Add(new Statement.Barrier(false, true)); return; }
        if (call.Intrinsic == IntrinsicKind.BufferIndex) {
            var array = receiver ?? throw Error(at, "Missing buffer receiver.");
            var type = ValueType(array.Expression) as ShaderType.Array ?? throw Error(at, "Buffer receiver is not an array.");
            var index = Read(args[0], body);
            stack.Push(new(new Expression.Access(array.Expression, index, Pointer(array.Expression, type.Element)), true)); return;
        }
        if (call.Intrinsic is IntrinsicKind.AtomicAdd or IntrinsicKind.AtomicExchange) {
            if (call.Owner is { Name: MetadataNames.k_StorageBufferName, ElementType: { } element }
                && !AtomicElementRule.Supports(element.Name)) {
                var method = $"{MetadataNames.GetTypeName(metadata, caller.GetDeclaringType())}.{metadata.GetString(caller.Name)}";
                var signature = caller.DecodeSignature(new KernelTypeProvider(), null);
                var details = new AtomicDiagnostic(call.Intrinsic.Value, element.Key, signature.GenericParameterCount,
                    [.. signature.ParameterTypes.Select(static p => p.IsByReference ? p.Key + "&" : p.Key)]);
                throw new ShaderCompilationException([AtomicElementRule.Error(details, method, at)]);
            }
            var array = receiver ?? throw Error(at, "Missing atomic buffer receiver.");
            var type = ValueType(array.Expression) as ShaderType.Array;
            var atomic = type?.Element as ShaderType.Atomic ?? throw Error(at, "Atomic receiver requires an integer writable array.");
            var pointer = new Expression.Access(array.Expression, Read(args[0], body), Pointer(array.Expression, atomic));
            var value = Convert(Read(args[1], body), atomic.Component, true);
            Push(new Expression.Call(call.Intrinsic == IntrinsicKind.AtomicAdd ? "atomicAdd" : "atomicExchange", [Address(pointer), value], atomic.Component, CallBinding.Builtin)); return;
        }
        if (call.Intrinsic == IntrinsicKind.MathGetComponent) {
            var vector = Read(receiver ?? throw Error(at, "Missing math receiver."), body);
            var component = "xyzw".IndexOf(call.Name[^1]);
            if (component < 0 || vector.Type is not ShaderType.Vector shape) throw Error(at, "Invalid math component.");
            Push(new Expression.Access(vector, Expression.U32((uint)component), shape.Component)); return;
        }
        bool BufferParameter(int index) => call.Signature.ParameterTypes[index].Name is MetadataNames.k_StorageBufferName or MetadataNames.k_ReadOnlyStorageBufferName
            or MetadataNames.k_UniformBufferName or MetadataNames.k_WorkgroupMemoryName;
        var values = args.Select((a, i) => call.Intrinsic is null && (call.Signature.ParameterTypes[i].IsByReference || BufferParameter(i))
            ? a.Place ? Address(a.Expression) : throw Error(at, "By-reference helper argument requires an address.")
            : Read(a, body)).ToArray();
        if (call.Intrinsic is IntrinsicKind.GetInput or IntrinsicKind.GetFlatInput) {
            if (_entry.Stage is not (ShaderStage.Vertex or ShaderStage.Fragment))
                throw Error(at, $"{call.Intrinsic} requires a graphics stage.");
            uint location = ConstantIndex(values[0], at), component = ConstantIndex(values[1], at);
            if (component > 3) throw Error(at, "Stage input component must be between 0 and 3.");
            var flat = call.Intrinsic == IntrinsicKind.GetFlatInput;
            if (!_inputs.TryGetValue((location, flat), out var input)) {
                var type = new ShaderType.Vector(4, ShaderType.F32);
                var parameter = Name("input");
                _entry.Arguments.Add(new(parameter, type, IntrinsicBinding(location, flat)));
                input = new Expression.Reference(parameter, type); _inputs.Add((location, flat), input);
            }
            Push(new Expression.Access(input, Expression.U32(component), ShaderType.F32)); return;
        }
        if (call.Intrinsic is IntrinsicKind.SetOutput or IntrinsicKind.SetFlatOutput or IntrinsicKind.SetPosition) {
            uint? location = call.Intrinsic == IntrinsicKind.SetPosition ? null : ConstantIndex(values[0], at);
            var flat = call.Intrinsic == IntrinsicKind.SetFlatOutput;
            if (!_outputs.TryGetValue((location, flat), out var target)) {
                var type = new ShaderType.Vector(4, ShaderType.F32);
                target = Place(Name("output"), type);
                _outputs.Add((location, flat), target);
                _entry.Body.Statements.Insert(0, new Statement.Declare(target.Name, type, null));
            }
            Store(target, new Expression.Construct(ValueType(target), location.HasValue ? values[1..] : values), body);
            return;
        }
        if (call.Intrinsic == IntrinsicKind.Discard) { body.Statements.Add(new Statement.Kill()); return; }
        if (call.Intrinsic is IntrinsicKind.Texture2DLoad or IntrinsicKind.Texture2DArrayLoad or IntrinsicKind.Texture2DSampleLevel or IntrinsicKind.Texture2DArraySampleLevel) {
            var texture = Read(receiver ?? throw Error(at, "Missing texture receiver."), body);
            var arrayed = call.Intrinsic is IntrinsicKind.Texture2DArrayLoad or IntrinsicKind.Texture2DArraySampleLevel;
            var sampled = call.Intrinsic is IntrinsicKind.Texture2DSampleLevel or IntrinsicKind.Texture2DArraySampleLevel;
            var coordinate = sampled ? 1 : 0;
            var coordinateType = sampled ? ShaderType.F32 : ShaderType.I32;
            var coordinates = new Expression.Construct(new ShaderType.Vector(2, coordinateType), values.Skip(coordinate).Take(2).Select(v => Convert(v, coordinateType)).ToArray());
            var operands = new List<Expression> { texture };
            if (sampled) operands.Add(values[0]);
            operands.Add(coordinates);
            if (arrayed) operands.Add(Convert(values[coordinate + 2], ShaderType.I32));
            var levelIndex = coordinate + (arrayed ? 3 : 2);
            operands.Add(levelIndex < values.Length - 1 ? Convert(values[levelIndex], sampled ? ShaderType.F32 : ShaderType.I32) : Zero(sampled ? ShaderType.F32 : ShaderType.I32));
            var texel = new Expression.Call(sampled ? "textureSampleLevel" : "textureLoad", operands, new ShaderType.Vector(4, ShaderType.F32), CallBinding.Builtin);
            Push(new Expression.Access(texel, Expression.U32(ConstantIndex(values[^1], at)), ShaderType.F32)); return;
        }
        if (call.Intrinsic == IntrinsicKind.UnpackHalf) {
            Expression HalfValue(Expression value) => new Expression.Access(new Expression.Call("unpack2x16float", [Convert(value, ShaderType.U32, true)], new ShaderType.Vector(2, ShaderType.F32), CallBinding.Builtin), Expression.U32(0), ShaderType.F32);
            if (values[0].Type is ShaderType.Vector vector) Push(new Expression.Construct(new ShaderType.Vector(vector.Size, ShaderType.F32), Enumerable.Range(0, vector.Size).Select(i => HalfValue(new Expression.Access(values[0], Expression.U32((uint)i), vector.Component))).ToArray()));
            else Push(HalfValue(values[0]));
            return;
        }
        if (call.Intrinsic == IntrinsicKind.MathConstruct) {
            var type = instruction.OpCode.Name == "newobj" || call.Name == ".ctor" ? MathType(call.DeclaringType[9..]) : Type(call.Signature.ReturnType);
            var components = values;
            if (type is ShaderType.Matrix matrix && values.Length == matrix.Rows * matrix.Columns)
                components = Enumerable.Range(0, matrix.Columns).Select(column => (Expression)new Expression.Construct(new ShaderType.Vector(matrix.Rows, matrix.Component),
                    Enumerable.Range(0, matrix.Rows).Select(row => values[row * matrix.Columns + column]).ToArray())).ToArray();
            if (type is ShaderType.Vector vector) components = components.Select(v => v.Type is ShaderType.Scalar ? Convert(v, vector.Component) : v).ToArray();
            var value = new Expression.Construct(type, components);
            if (receiver is not null) Store(receiver.Expression, value, body); else Push(value);
            return;
        }
        if (call.Intrinsic is IntrinsicKind.MathAdd or IntrinsicKind.MathSubtract or IntrinsicKind.MathMultiply or IntrinsicKind.MathDivide or IntrinsicKind.MathMul) {
            var op = call.Intrinsic switch { IntrinsicKind.MathAdd => "+", IntrinsicKind.MathSubtract => "-", IntrinsicKind.MathDivide => "/", _ => "*" };
            var resultType = Type(call.Signature.ReturnType);
            if (call.Intrinsic != IntrinsicKind.MathMul && resultType is ShaderType.Matrix matrix) {
                var columnType = new ShaderType.Vector(matrix.Rows, matrix.Component);
                Expression Column(Expression value, int column) => value.Type is ShaderType.Matrix
                    ? new Expression.Access(value, Expression.U32((uint)column), columnType)
                    : new Expression.Construct(columnType, [Convert(value, matrix.Component)]);
                Push(new Expression.Construct(matrix, Enumerable.Range(0, matrix.Columns).Select(column =>
                    (Expression)new Expression.Binary(op, Column(values[0], column), Column(values[1], column), columnType)).ToArray()));
            }
            else Push(new Expression.Binary(op, values[0], values[1], resultType));
            return;
        }
        if (call.Intrinsic == IntrinsicKind.MathNegate) { Push(new Expression.Unary("-", values[0], values[0].Type)); return; }
        if (call.Intrinsic is IntrinsicKind.AsFloat or IntrinsicKind.AsUInt) {
            Push(Convert(values[0], Type(call.Signature.ReturnType), bitcast: true));
            return;
        }
        if (call.Intrinsic == IntrinsicKind.Select) {
            var value = call.DeclaringType == "Sia.Math.math" ? new Expression.Select(values[2], values[1], values[0])
                : new Expression.Select(Truth(values[0]), values[1], values[2]);
            Push(value); return;
        }
        var builtin = call.Intrinsic switch {
            IntrinsicKind.InverseSqrt => "inverseSqrt",
            IntrinsicKind.MultiplyAddEstimate => "fma",
            IntrinsicKind.Sqrt => "sqrt",
            IntrinsicKind.Sin => "sin",
            IntrinsicKind.Cos => "cos",
            IntrinsicKind.Pow => "pow",
            IntrinsicKind.Abs => "abs",
            IntrinsicKind.Floor => "floor",
            IntrinsicKind.MathDot => "dot",
            IntrinsicKind.MathCross => "cross",
            IntrinsicKind.MathNormalize => "normalize",
            IntrinsicKind.MathMin => "min",
            IntrinsicKind.MathMax => "max",
            IntrinsicKind.MathClamp => "clamp",
            IntrinsicKind.MathSaturate => "saturate",
            IntrinsicKind.MathReflect => "reflect",
            IntrinsicKind.MathAny => "any",
            IntrinsicKind.MathAll => "all",
            IntrinsicKind.MathTranspose => "transpose",
            _ => null
        };
        if (builtin is not null) { Push(new Expression.Call(builtin, values, Type(call.Signature.ReturnType), CallBinding.Builtin)); return; }
        if (call.Intrinsic is not null) throw Error(at, $"Runtime intrinsic {call.Intrinsic} requires further lowering.");
        if (MetadataTokens.EntityHandle(call.MetadataToken).Kind != HandleKind.MethodDefinition) {
            var hint = call.DeclaringType.StartsWith("Sia.Shader.", StringComparison.Ordinal)
                ? " Supply the matching Sia.Shader.dll image as intrinsics." : "";
            throw Error(at, $"Runtime helper {call.DeclaringType}.{call.Name} needs explicit supported shader metadata.{hint}");
        }
        if (calls.IsValueConstructor(call) && Type(call.Owner) is ShaderType.Structure constructed) {
            var arguments = values.Select((v, i) => Convert(v, Type(call.Signature.ParameterTypes[i]), true)).ToArray();
            if (DirectConstructor(call, constructed)) {
                var value = new Expression.Construct(constructed, arguments);
                if (receiver is not null) Store(receiver.Expression, value, body); else Push(value);
                return;
            }
            if (!_activeHelpers.Add(call.MetadataToken)) throw Error(at, "Recursive shader constructors are unsupported.");
            var constructor = new ShaderFunction(Name("constructor")) { ReturnType = constructed };
            var parameters = call.Signature.ParameterTypes.Select((type, i) => new FunctionArgument("p" + i, Type(type))).ToArray();
            constructor.Arguments.AddRange(parameters);
            var place = Place(Name("constructed"), constructed);
            constructor.Body.Statements.Add(new Statement.Declare(place.Name, constructed, null));
            var inputs = new[] { new Value(place, true) }.Concat(parameters.Select(p => new Value(new Expression.Reference(p.Name, p.Type)))).ToArray();
            Function(constructor, call.MetadataToken, inputs, returnOverride: new Expression.Load(place), context: call.Context);
            _activeHelpers.Remove(call.MetadataToken);
            _module.Functions.Insert(0, constructor);
            var construction = new Expression.Call(constructor.Name, arguments, constructed, CallBinding.Function);
            if (receiver is not null) Store(receiver.Expression, construction, body); else Push(construction);
            return;
        }
        if (receiver is not null && AutoProperty(call, receiver, values, stack, body)) return;
        if (call.IsInstance) throw Error(at, "Instance helpers require a supported intrinsic, constructor or auto-property.");
        var parameterTypes = call.Signature.ParameterTypes.Select((type, i) => BufferParameter(i) ? values[i].Type : Type(type)).ToArray();
        var instance = call.Context is null ? "" : call.Owner.Key + ":" + string.Join(",", call.Context.Method.Select(t => t.Key));
        var key = (call.MetadataToken, instance);
        var variants = _helpers.GetValueOrDefault(key);
        var helper = variants?.FirstOrDefault(h => h.Arguments.Select(a => a.Type).SequenceEqual(parameterTypes));
        if (helper is null) {
            if (!_activeHelpers.Add(call.MetadataToken)) throw Error(at, "Recursive shader helpers are unsupported.");
            helper = new ShaderFunction(Name("helper")) { ReturnType = Type(call.Signature.ReturnType) };
            var parameters = parameterTypes.Select((type, i) => new FunctionArgument("p" + i, type)).ToArray();
            helper.Arguments.AddRange(parameters);
            var inputs = parameters.Select(p => new Value(new Expression.Reference(p.Name, p.Type), p.Type is ShaderType.Pointer)).ToArray();
            Function(helper, call.MetadataToken, inputs, context: call.Context);
            _activeHelpers.Remove(call.MetadataToken);
            if (variants is null) _helpers.Add(key, variants = []);
            variants.Add(helper); _module.Functions.Insert(0, helper);
        }
        var invocation = new Expression.Call(helper.Name, values.Select((value, i) => Convert(value, helper.Arguments[i].Type, true)).ToArray(), helper.ReturnType, CallBinding.Function);
        if (helper.ReturnType is ShaderType.Void) body.Statements.Add(new Statement.Evaluate(invocation)); else Push(invocation);
    }
    private static uint ConstantIndex(Expression value, int offset)
    {
        if (!ConstantEvaluator.TryEvaluate(value, out var constant) || constant is not Expression.Literal literal)
            throw Error(offset, "Shader IO location and texture component must be constant.");
        return System.Convert.ToUInt32(literal.Value);
    }
}
