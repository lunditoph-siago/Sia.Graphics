using System.Globalization;
using System.Text;
using Sia.Shader.Compiler.Translation;
using Sia.Shader.Compiler.Translation.IR;
using Sia.Shader.Compiler.Translation.Legalization;

namespace Sia.Shader.Compiler.Hlsl;

public static class HlslWriter
{
    public static string Write(Module module, List<IoBinding>? fragmentInputs = null)
    {
        ArgumentNullException.ThrowIfNull(module);
        var canonical = CanonicalShaderPipeline.Prepare(module);
        return WritePrepared(StructuredModuleLowering.Run(canonical), fragmentInputs);
    }

    internal static string WritePrepared(Module module, List<IoBinding>? fragmentInputs)
        => new Writer(module, fragmentInputs).Emit();

    private static NotSupportedException Unsupported(string detail)
        => new($"HLSL output does not support {detail}.");

    private static string Id(string name) => "v_" + name;

    private static string TypeName(ShaderType type) => type switch {
        ShaderType.Void => "void",
        ShaderType.Scalar { Kind: ScalarKind.Bool } => "bool",
        ShaderType.Scalar { Kind: ScalarKind.Sint or ScalarKind.AbstractInt, Width: 4 } => "int",
        ShaderType.Scalar { Kind: ScalarKind.Uint, Width: 4 } => "uint",
        ShaderType.Scalar { Kind: ScalarKind.Float or ScalarKind.AbstractFloat, Width: 4 } => "float",
        ShaderType.Vector v => TypeName(v.Component) + v.Size,
        // HLSL maps a logical column to a row, reversing matrix multiplication order.
        ShaderType.Matrix m => $"{TypeName(m.Component)}{m.Columns}x{m.Rows}",
        ShaderType.Structure s => Id(s.Name),
        ShaderType.Atomic a => TypeName(a.Component),
        ShaderType.Sampler s => s.Comparison ? "SamplerComparisonState" : "SamplerState",
        ShaderType.Image { Dimension: ImageDimension.D2, Multisampled: false, StorageFormat: null } image =>
            $"Texture2D{(image.Arrayed ? "Array" : "")}<{TypeName(image.Component)}{(image.Depth ? "" : "4")}>",
        _ => throw Unsupported($"type {type}")
    };

    private static string Declare(ShaderType type, string name) => type switch {
        ShaderType.Array { Length: uint length } a => Declare(a.Element, $"{name}[{length}]"),
        ShaderType.Pointer { Base: ShaderType.Array array, Space: AddressSpace.Storage } p =>
            $"{BufferType(array.Element, p.Access)} {name}",
        ShaderType.Pointer p => (p.Access == StorageAccess.Read ? "in " : "inout ") + Declare(p.Base, name),
        _ => $"{TypeName(type)} {name}"
    };

    private static string BufferType(ShaderType element, StorageAccess access)
        => $"{(access == StorageAccess.Read ? "" : "RW")}StructuredBuffer<{TypeName(element)}>";

    private static string Interpolation(IoBinding? binding)
    {
        var mode = binding?.Interpolation switch {
            "flat" => "nointerpolation ",
            "linear" => "noperspective ",
            null or "perspective" => "",
            _ => throw Unsupported($"interpolation {binding.Interpolation}")
        };
        return mode + (binding?.Sampling switch { "centroid" => "centroid ", "sample" => "sample ", _ => "" });
    }

    private static string Semantic(IoBinding? binding, bool color)
    {
        if (binding == null) return "";
        if (binding.Location is uint location)
            return color ? $" : SV_Target{location}" : $" : TEXCOORD{location}";
        return " : " + (binding.Builtin switch {
            "global_invocation_id" => "SV_DispatchThreadID",
            "local_invocation_id" => "SV_GroupThreadID",
            "local_invocation_index" => "SV_GroupIndex",
            "workgroup_id" => "SV_GroupID",
            "position" => "SV_Position",
            "vertex_index" => "SV_VertexID",
            "instance_index" => "SV_InstanceID",
            "front_facing" => "SV_IsFrontFace",
            "frag_depth" => "SV_Depth",
            "sample_index" => "SV_SampleIndex",
            "sample_mask" => "SV_Coverage",
            "primitive_index" => "SV_PrimitiveID",
            _ => throw Unsupported($"stage IO {binding}")
        });
    }

    private static string Literal(Expression.Literal literal)
    {
        if (literal.Value is bool flag) return flag ? "true" : "false";
        if (literal.Value is int.MinValue) return "(-2147483647 - 1)";
        if (literal.Value is float f) {
            if (!float.IsFinite(f)) return $"asfloat({BitConverter.SingleToUInt32Bits(f)}u)";
            var value = f.ToString("R", CultureInfo.InvariantCulture);
            // DXC parses an integral token such as 2f as a malformed integer.
            return value + (value.Contains('.') || value.Contains('E') ? "f" : ".0f");
        }
        var scalar = (ShaderType.Scalar)literal.Type;
        if (scalar.Width != 4) throw Unsupported($"literal {literal.Type}");
        return Convert.ToString(literal.Value, CultureInfo.InvariantCulture) + (scalar.Kind == ScalarKind.Uint ? "u" : "");
    }

    private sealed class Writer(Module module, List<IoBinding>? fragmentInputs)
    {
        private readonly StringBuilder _text = new();
        private readonly HashSet<string> _wrappers = [];
        private int _indent;
        private int _next;

        private void Line(string text) => _text.Append(' ', 4 * _indent).Append(text).Append('\n');

        private void Open(string text)
        {
            Line(text + "{");
            _indent++;
        }

        private void Close(string suffix = "")
        {
            _indent--;
            Line("}" + suffix);
        }

        public string Emit()
        {
            if (module.VulkanMemoryModel) throw Unsupported("the Vulkan memory model");
            foreach (var global in module.Globals)
                if (global is { Space: AddressSpace.Storage, Type: ShaderType.Structure { Members: [{ Type: ShaderType.Array }] } })
                    _wrappers.Add(global.Name);

            foreach (var structure in module.Structures) {
                if (module.Globals.Any(g => _wrappers.Contains(g.Name) && g.Type == structure)) continue;
                Structure(structure);
            }
            foreach (var constant in module.Constants) {
                if (constant.Value == null || constant.IsOverride || constant.IsSpecialization)
                    throw Unsupported($"unresolved specialization constant {constant.Name}");
                Line($"static const {Declare(constant.Type, Id(constant.Name))} = {Expr(constant.Value)};");
            }
            if (fragmentInputs != null)
                Line("cbuffer SiaDraw : register(b0, space1) { uint firstVertex; uint firstInstance; };");
            foreach (var global in module.Globals) Global(global);
            foreach (var helper in module.Functions.Where(f => f.Stage == null))
                Line(Signature(helper, false) + ";");
            foreach (var function in module.Functions) Function(function);
            return _text.ToString();
        }

        private void Structure(ShaderType.Structure structure)
        {
            var color = module.Functions.Any(f => f.Stage == ShaderStage.Fragment && f.ReturnType == structure);
            var name = TypeName(structure);
            Open($"struct {name} ");
            uint cursor = 0;
            // DXIL links by register and semantic. Put unused vertex outputs after the fragment inputs.
            IEnumerable<StructMember> members = structure.Members;
            if (fragmentInputs != null && module.Functions.Any(f => f.Stage == ShaderStage.Vertex && f.ReturnType == structure))
                members = members.OrderBy(m => {
                    var index = fragmentInputs.FindIndex(b => b.Location == m.Binding?.Location && b.Builtin == m.Binding?.Builtin);
                    return index < 0 ? int.MaxValue : index;
                });
            foreach (var member in members) {
                if (member.Offset is uint offset) {
                    if (offset < cursor || (offset - cursor) % 4 != 0) throw Unsupported("unaligned structure members");
                    for (; cursor < offset; cursor += 4) Line($"uint pad_{cursor};");
                    cursor = checked(cursor + TypeLayout.Of(member.Type).Size);
                }
                Line(Interpolation(member.Binding) + Declare(member.Type, Id(member.Name)) + Semantic(member.Binding, color) + ";");
            }
            // Pad nested structs to the GPU stride because DXC stops at the last field.
            if (cursor != 0 && structure.Members.All(m => m.Offset.HasValue)) {
                var layout = TypeLayout.Of(structure);
                if (!layout.IsRuntimeSized)
                    for (; cursor < layout.Size; cursor += 4) Line($"uint pad_{cursor};");
            }
            Close(";");
            if (structure.Members.Any(m => m.Type is ShaderType.Array)) return;
            var parameters = structure.Members.Select(m => Declare(m.Type, Id(m.Name)));
            Open($"{name} make_{name}({string.Join(", ", parameters)}) ");
            Line($"{name} value = ({name})0;");
            foreach (var member in structure.Members) Line($"value.{Id(member.Name)} = {Id(member.Name)};");
            Line("return value;");
            Close();
        }

        private void Global(GlobalVariable global)
        {
            var name = Id(global.Name);
            if (global.Space == AddressSpace.Private) {
                var value = global.Initializer == null ? "" : " = " + Expr(global.Initializer);
                Line($"static {Declare(global.Type, name)}{value};");
                return;
            }
            if (global.Space == AddressSpace.Workgroup) {
                Line($"groupshared {Declare(global.Type, name)};");
                return;
            }
            if (global.Binding is not { } slot)
                throw Unsupported($"unbound {global.Space} resource {global.Name}, use the packed uniform ABI");
            var (resource, register) = global.Space switch {
                AddressSpace.Storage => (BufferType(global.Type switch {
                    ShaderType.Structure { Members: [{ Type: ShaderType.Array a }] } => a.Element,
                    ShaderType.Array a => a.Element,
                    _ => throw Unsupported($"non-array storage resource {global.Name}")
                }, global.Access), global.Access == StorageAccess.Read ? "t" : "u"),
                AddressSpace.Uniform => ($"ConstantBuffer<{TypeName(global.Type)}>", "b"),
                AddressSpace.Handle => (TypeName(global.Type), global.Type is ShaderType.Sampler ? "s" : "t"),
                _ => throw Unsupported($"address space {global.Space}")
            };
            Line($"{resource} {name} : register({register}{slot.Binding}, space{slot.Group});");
        }

        private static string Signature(ShaderFunction function, bool groupIndex)
        {
            var name = function.Stage == null ? Id(function.Name) : function.Name;
            var args = function.Arguments.Select(a =>
                Interpolation(a.Binding) + Declare(a.Type, Id(a.Name)) + Semantic(a.Binding, false)).ToList();
            if (groupIndex) args.Add("uint groupIndex : SV_GroupIndex");
            var output = Semantic(function.ReturnBinding, function.Stage == ShaderStage.Fragment);
            return $"{TypeName(function.ReturnType)} {name}({string.Join(", ", args)}){output}";
        }

        private void Function(ShaderFunction function)
        {
            var initialize = function.Stage == ShaderStage.Compute && module.WorkgroupInitializationRequired
                && module.Globals.Any(g => g.Space == AddressSpace.Workgroup);
            var index = function.Arguments.FirstOrDefault(a => a.Binding?.Builtin == "local_invocation_index");
            if (function.Stage == ShaderStage.Compute)
                Line($"[numthreads({string.Join(", ", function.WorkgroupSize.Select(Expr))})]");
            else if (function.Stage is ShaderStage.Mesh or ShaderStage.Task) throw Unsupported($"stage {function.Stage}");
            if (function.EarlyDepthTest) Line("[earlydepthstencil]");
            Open(Signature(function, initialize && index == null) + " ");
            if (fragmentInputs != null && function.Stage == ShaderStage.Vertex) {
                foreach (var arg in function.Arguments) {
                    var name = Id(arg.Name);
                    ApplyDrawOffset(name, arg.Binding);
                    if (arg.Type is ShaderType.Structure structure)
                        foreach (var member in structure.Members)
                            ApplyDrawOffset($"{name}.{Id(member.Name)}", member.Binding);
                }
            }
            if (initialize) {
                Open($"if ({(index == null ? "groupIndex" : Id(index.Name))} == 0) ");
                foreach (var global in module.Globals.Where(g => g.Space == AddressSpace.Workgroup)) {
                    var name = Id(global.Name);
                    if (global.Type is ShaderType.Array { Length: uint n } array)
                        Line($"for (uint i = 0; i < {n}u; ++i) {name}[i] = ({TypeName(array.Element)})0;");
                    else Line($"{name} = ({TypeName(global.Type)})0;");
                }
                Close();
                Line("GroupMemoryBarrierWithGroupSync();");
            }
            Body(function.Body);
            Close();
        }

        private void ApplyDrawOffset(string name, IoBinding? binding)
        {
            if (binding?.Builtin == "vertex_index") Line($"{name} += firstVertex;");
            if (binding?.Builtin == "instance_index") Line($"{name} += firstInstance;");
        }

        private void Body(Block block, Action? continuing = null)
        {
            foreach (var statement in block.Statements) {
                switch (statement) {
                    case Statement.Nested n:
                        Open("");
                        Body(n.Body, continuing);
                        Close();
                        break;
                    case Statement.Declare d:
                        var init = d.Initializer != null ? " = " + Expr(d.Initializer)
                            : d.Initialize ? $" = ({Declare(d.Type, "").Trim()})0" : "";
                        Line(Declare(d.Type, Id(d.Name)) + init + ";");
                        break;
                    case Statement.Store s:
                        Line($"{Expr(s.Target)} = {Expr(s.Value)};");
                        break;
                    case Statement.Evaluate e:
                        var expression = Expr(e.Value);
                        Line(e.Value.Type is ShaderType.Void ? expression + ";" : $"(void)({expression});");
                        break;
                    case Statement.If i:
                        Open($"if ({Expr(i.Condition)}) ");
                        Body(i.Accept, continuing);
                        Close();
                        if (i.Reject.Statements.Count > 0) {
                            Open("else ");
                            Body(i.Reject, continuing);
                            Close();
                        }
                        break;
                    case Statement.Loop loop:
                        var active = $"active_{_next++}";
                        Open($"for (bool {active} = true; {active};) ");
                        void Continue()
                        {
                            if (loop.Continuing.Statements.Count == 0 && loop.BreakIf == null) return;
                            Open("");
                            Body(loop.Continuing);
                            if (loop.BreakIf != null) Line($"{active} = !({Expr(loop.BreakIf)});");
                            Close();
                        }
                        Body(loop.Body, Continue);
                        Continue();
                        Close();
                        break;
                    case Statement.Switch s:
                        Open($"switch ({Expr(s.Selector)}) ");
                        foreach (var c in s.Cases) {
                            foreach (var label in c.Values) Line($"case {Expr(label)}:");
                            if (c.IsDefault) Line("default:");
                            Open("");
                            Body(c.Body, continuing);
                            Line("break;");
                            Close();
                        }
                        Close();
                        break;
                    case Statement.Return r:
                        Line(r.Value == null ? "return;" : $"return {Expr(r.Value)};");
                        break;
                    case Statement.Break:
                        Line("break;");
                        break;
                    case Statement.Continue:
                        continuing?.Invoke();
                        Line("continue;");
                        break;
                    case Statement.Kill or Statement.InvocationKill:
                        Line("discard;");
                        break;
                    case Statement.Barrier { Subgroup: false, NativeMemory: null } b:
                        Barrier(b.Storage || b.Texture, b.Workgroup, true);
                        break;
                    case Statement.MemoryBarrier { Subgroup: false, NativeMemory: null } b:
                        Barrier(b.Storage || b.Texture, b.Workgroup, false);
                        break;
                    default:
                        throw Unsupported($"statement {statement.GetType().Name}");
                }
            }
        }

        private void Barrier(bool device, bool group, bool sync)
        {
            var kind = device ? group ? "All" : "Device" : "Group";
            Line($"{kind}MemoryBarrier{(sync ? "WithGroupSync" : "")}();");
        }

        private string Expr(Expression expression) => expression switch {
            Expression.Literal l => Literal(l),
            Expression.Reference r => Id(r.Name),
            Expression.Load l => Expr(l.Pointer),
            Expression.Unary { Operator: "&" or "*" } u => Expr(u.Operand),
            Expression.Unary u => $"({u.Operator}{Expr(u.Operand)})",
            Expression.Binary { Operator: "*" } b when
                b.Left.Type is ShaderType.Matrix && b.Right.Type is ShaderType.Matrix or ShaderType.Vector
                || b.Right.Type is ShaderType.Matrix && b.Left.Type is ShaderType.Vector =>
                $"mul({Expr(b.Right)}, {Expr(b.Left)})",
            Expression.Binary { Operator: "&&" or "||" } b => Logical(b),
            Expression.Binary b => $"({Expr(b.Left)} {b.Operator} {Expr(b.Right)})",
            Expression.Call c => Call(c),
            Expression.Construct { Components.Count: 0 } c => $"({TypeName(c.Type)})0",
            Expression.Construct { Type: ShaderType.Vector, Components.Count: 1 } c =>
                $"({TypeName(c.Type)})({Expr(c.Components[0])})",
            Expression.Construct c => $"{(c.Type is ShaderType.Structure ? "make_" : "")}{TypeName(c.Type)}({string.Join(", ", c.Components.Select(Expr))})",
            Expression.Convert { Bitcast: true } c => $"{Bitcast(c.Type)}({Expr(c.Operand)})",
            Expression.Convert c => $"({TypeName(c.Type)})({Expr(c.Operand)})",
            Expression.Access a => $"{Expr(a.Base)}[{Expr(a.Index)}]",
            Expression.Member { Base: Expression.Reference r } when _wrappers.Contains(r.Name) => Id(r.Name),
            Expression.Member m => $"{Expr(m.Base)}.{Id(m.Name)}",
            Expression.Swizzle s => $"{Expr(s.Vector)}.{s.Components}",
            Expression.Select { Condition.Type: ShaderType.Vector } s =>
                $"select({Expr(s.Condition)}, {Expr(s.Accept)}, {Expr(s.Reject)})",
            Expression.Select s => $"({Expr(s.Condition)} ? {Expr(s.Accept)} : {Expr(s.Reject)})",
            _ => throw Unsupported($"expression {expression.GetType().Name}")
        };

        private string Logical(Expression.Binary binary)
        {
            // Constants and deferred functions can retain logical expressions after graph lowering.
            var left = Expr(binary.Left);
            var start = _text.Length;
            var right = Expr(binary.Right);
            if (_text.Length != start) {
                throw new ShaderException(DiagnosticStage.Validation,
                    $"HLSL cannot move statements outside the right operand of '{binary.Operator}'.",
                    binary.Right.Span == default ? binary.Span : binary.Right.Span);
            }
            return $"({left} {binary.Operator} {right})";
        }

        private static string Bitcast(ShaderType type) => type switch {
            ShaderType.Vector vector => Bitcast(vector.Component),
            ShaderType.Scalar { Width: 4, Kind: ScalarKind.Float } => "asfloat",
            ShaderType.Scalar { Width: 4, Kind: ScalarKind.Uint } => "asuint",
            ShaderType.Scalar { Width: 4, Kind: ScalarKind.Sint } => "asint",
            _ => throw Unsupported($"bitcast to {type}")
        };

        private string Call(Expression.Call call)
        {
            var args = call.Arguments.Select(Expr).ToArray();
            if (call.Binding == CallBinding.Function) return $"{Id(call.Function)}({string.Join(", ", args)})";
            switch (call.Function) {
                case "textureLoad" or "textureSample" or "textureSampleLevel":
                    var image = (ShaderType.Image)call.Arguments[0].Type;
                    if (call.Function == "textureLoad")
                        return $"{args[0]}.Load(int{(image.Arrayed ? 4 : 3)}({string.Join(", ", args[1..])}))";
                    var sample = call.Function == "textureSample" ? "Sample" : "SampleLevel";
                    var uv = image.Arrayed ? $"float3({args[2]}, {args[3]})" : args[2];
                    var tail = string.Concat(args.Skip(image.Arrayed ? 4 : 3).Select(a => ", " + a));
                    return $"{args[0]}.{sample}({args[1]}, {uv}{tail})";
                case "arrayLength":
                    var length = $"length_{_next++}";
                    Line($"uint {length}, stride_{length};");
                    Line($"{args[0]}.GetDimensions({length}, stride_{length});");
                    return length;
                case "unpack2x16float":
                    return $"f16tof32(uint2({args[0]}, ({args[0]}) >> 16u))";
                case "atomicAdd" or "atomicExchange" or "atomicSub" or "atomicAnd" or "atomicOr" or "atomicXor"
                    or "atomicMin" or "atomicMax" or "atomicLoad" or "atomicStore":
                    var load = call.Function == "atomicLoad";
                    var store = call.Function == "atomicStore";
                    var operation = call.Function switch {
                        "atomicLoad" or "atomicSub" => "Add",
                        "atomicStore" => "Exchange",
                        _ => call.Function[6..]
                    };
                    var operand = load ? "0" : call.Function == "atomicSub" ? $"-({args[1]})" : args[1];
                    var instruction = $"Interlocked{operation}({args[0]}, {operand}";
                    var old = $"old_{_next++}";
                    Line($"{TypeName(store ? call.Arguments[1].Type : call.Type)} {old};");
                    if (store) return $"{instruction}, {old})";
                    Line($"{instruction}, {old});");
                    return old;
            }

            var function = call.Function switch {
                "abs" or "acos" or "all" or "any" or "asin" or "atan" or "atan2" or "ceil" or "clamp"
                    or "cos" or "cosh" or "cross" or "degrees" or "determinant" or "distance" or "dot"
                    or "exp" or "exp2" or "floor" or "fwidth" or "length" or "log" or "log2"
                    or "max" or "min" or "normalize" or "pow" or "radians" or "reflect" or "refract"
                    or "round" or "saturate" or "sign" or "sin" or "sinh" or "smoothstep" or "sqrt"
                    or "step" or "tan" or "tanh" or "transpose" or "trunc" => call.Function,
                "fma" => "mad",
                "inverseSqrt" => "rsqrt",
                "mix" => "lerp",
                "fract" => "frac",
                "isNan" => "isnan",
                "isInf" => "isinf",
                "dpdx" => "ddx",
                "dpdy" => "ddy",
                "dpdxCoarse" => "ddx_coarse",
                "dpdyCoarse" => "ddy_coarse",
                "dpdxFine" => "ddx_fine",
                "dpdyFine" => "ddy_fine",
                "countOneBits" => "countbits",
                "reverseBits" => "reversebits",
                _ => throw Unsupported($"builtin '{call.Function}'")
            };
            return $"{function}({string.Join(", ", args)})";
        }
    }
}
