using Sia.Shader.Compiler.Spirv;

namespace Sia.Shader.Compiler.Translation.IR;

public sealed class Module
{
    public bool VulkanMemoryModel { get; set; }
    public bool WorkgroupInitializationRequired { get; set; } = true;
    public List<ShaderType.Structure> Structures { get; } = [];
    public List<GlobalVariable> Globals { get; } = [];
    public List<ShaderConstant> Constants { get; } = [];
    public List<ShaderFunction> Functions { get; } = [];
    public HashSet<string> Enables { get; } = new(StringComparer.Ordinal);
    public List<DiagnosticFilter> DiagnosticFilters { get; } = [];

    public static bool SupportsEnable(string name) => name is "f16" or "subgroups" or "clip_distances" or "dual_source_blending"
        or "wgpu_mesh_shader" or "wgpu_ray_query" or "wgpu_ray_query_vertex_return" or "wgpu_ray_tracing_pipeline"
        or "wgpu_cooperative_matrix" or "draw_index" or "primitive_index" or "wgpu_per_vertex" or "wgpu_binding_array" or "wgpu_int16";

    public Module WithFunctions(IEnumerable<ShaderFunction> functions)
    {
        var output = new Module {
            VulkanMemoryModel = VulkanMemoryModel,
            WorkgroupInitializationRequired = WorkgroupInitializationRequired
        };
        output.Structures.AddRange(Structures);
        output.Constants.AddRange(Constants);
        output.Globals.AddRange(Globals);
        output.Enables.UnionWith(Enables);
        output.DiagnosticFilters.AddRange(DiagnosticFilters);
        output.Functions.AddRange(functions);
        return output;
    }
}

public enum DiagnosticSeverity { Off, Info, Warning, Error }
public sealed record DiagnosticFilter(DiagnosticSeverity Severity, string Rule, string? Namespace = null);

public sealed record ShaderConstant(string Name, ShaderType Type, Expression? Value,
    bool IsOverride = false, uint? OverrideId = null)
{
    public bool IsSpecialization { get; init; }
}
public sealed record GlobalVariable(string Name, ShaderType Type, AddressSpace Space,
    StorageAccess Access = StorageAccess.ReadWrite, ResourceBinding? Binding = null, Expression? Initializer = null)
{
    public MemoryDecorations MemoryDecorations { get; init; }
}
public sealed record FunctionArgument(string Name, ShaderType Type, IoBinding? Binding = null);

public sealed class ShaderFunction(string name, Block? body = null)
{
    public string Name { get; set; } = name;
    public List<FunctionArgument> Arguments { get; } = [];
    public ShaderType ReturnType { get; set; } = new ShaderType.Void();
    public IoBinding? ReturnBinding { get; set; }
    public ShaderStage? Stage { get; set; }
    public string? TaskPayload { get; set; }
    public string? MeshOutput { get; set; }
    public Expression[] WorkgroupSize { get; set; } = [Expression.U32(1), Expression.U32(1), Expression.U32(1)];
    public Block Body { get; set; } = body ?? new();
    public bool EarlyDepthTest { get; set; }
    public string? ConservativeDepth { get; set; }
    public List<DiagnosticFilter> DiagnosticFilters { get; } = [];

    public ShaderFunction WithBody(Block body)
    {
        ArgumentNullException.ThrowIfNull(body);
        var copy = new ShaderFunction(Name, body) {
            ReturnType = ReturnType,
            ReturnBinding = ReturnBinding,
            Stage = Stage,
            TaskPayload = TaskPayload,
            MeshOutput = MeshOutput,
            WorkgroupSize = [.. WorkgroupSize],
            EarlyDepthTest = EarlyDepthTest,
            ConservativeDepth = ConservativeDepth
        };
        copy.Arguments.AddRange(Arguments);
        copy.DiagnosticFilters.AddRange(DiagnosticFilters);
        return copy;
    }
}

public enum CallBinding { Function = 1, Builtin = 2 }

public abstract record Expression(ShaderType Type)
{
    public SourceSpan Span { get; init; }
    public sealed record Literal(object Value, ShaderType ValueType) : Expression(ValueType);
    public sealed record HelperInvocation() : Expression(ShaderType.Bool);
    public sealed record Undefined(ShaderType ValueType) : Expression(ValueType);
    public sealed record Reference(string Name, ShaderType ValueType) : Expression(ValueType);
    public sealed record Load(Expression Pointer) : Expression(Pointer.Type is ShaderType.Pointer p ? p.Base : Pointer.Type)
    {
        public SpirvMemoryAccess? MemoryAccess { get; init; }
    }
    public sealed record Unary(string Operator, Expression Operand, ShaderType ValueType) : Expression(ValueType);
    public sealed record Binary(string Operator, Expression Left, Expression Right, ShaderType ValueType) : Expression(ValueType);
    public sealed record Call(string Function, IReadOnlyList<Expression> Arguments, ShaderType ValueType, CallBinding Binding) : Expression(ValueType)
    {
        public SpirvAtomicMemory? AtomicMemory { get; init; }
        public SpirvMemoryAccess? MemoryAccess { get; init; }
        public SpirvImageAccess? ImageAccess { get; init; }
    }
    public sealed record Construct(ShaderType ValueType, IReadOnlyList<Expression> Components) : Expression(ValueType);
    public sealed record Convert(ShaderType ValueType, Expression Operand, bool Bitcast = false) : Expression(ValueType);
    public sealed record Access(Expression Base, Expression Index, ShaderType ValueType) : Expression(ValueType);
    public sealed record Member(Expression Base, string Name, ShaderType ValueType) : Expression(ValueType);
    public sealed record Swizzle(Expression Vector, string Components, ShaderType ValueType) : Expression(ValueType);
    public sealed record Select(Expression Condition, Expression Accept, Expression Reject) : Expression(Accept.Type);
    public static Literal U32(uint value) => new(value, ShaderType.U32);
    public static Literal I32(int value) => new(value, ShaderType.I32);
    public static Literal Bool(bool value) => new(value, ShaderType.Bool);
}

public sealed class Block
{
    public List<Statement> Statements { get; } = [];
    public List<DiagnosticFilter> DiagnosticFilters { get; } = [];
}

public sealed record MeshOutputField(string Name, ShaderType Type, uint Capacity, IoBinding Binding, bool PerPrimitive);
public sealed record EntryInterfaceField(string Name, ShaderType Type, IoBinding Binding, bool Input);

public abstract record Statement
{
    public SourceSpan Span { get; init; }
    public sealed record Nested(Block Body) : Statement;
    public sealed record Declare(string Name, ShaderType Type, Expression? Initializer, bool Mutable = true) : Statement
    {
        public bool Initialize { get; init; } = true;
    }
    public sealed record Store(Expression Target, Expression Value) : Statement
    {
        public SpirvMemoryAccess? MemoryAccess { get; init; }
    }
    public sealed record Evaluate(Expression Value) : Statement;
    public sealed record MeshStore(MeshOutputField Field, Expression Index, Expression Value) : Statement;
    public sealed record MeshSetOutputs(Expression Vertices, Expression Primitives) : Statement;
    public sealed record TaskDispatch(Expression Dimensions, string? Payload) : Statement;
    public sealed record If(Expression Condition, Block Accept, Block Reject) : Statement;
    public sealed record Loop(Block Body, Block Continuing, Expression? BreakIf = null) : Statement;
    public sealed record Switch(Expression Selector, IReadOnlyList<SwitchCase> Cases) : Statement;
    public sealed record Return(Expression? Value = null) : Statement;
    public sealed record Unreachable : Statement;
    public sealed record InvocationKill : Statement
    {
        public bool ExplicitTermination { get; init; }
    }
    public sealed record Break : Statement;
    public sealed record Continue : Statement;
    public sealed record Kill : Statement;
    public sealed record Barrier(bool Storage, bool Workgroup, bool Texture = false, bool Subgroup = false) : Statement
    {
        public SpirvBarrierMemory? NativeMemory { get; init; }
    }
    public sealed record MemoryBarrier(bool Storage, bool Workgroup, bool Texture = false, bool Subgroup = false) : Statement
    {
        public SpirvBarrierMemory? NativeMemory { get; init; }
    }
}

public sealed record SwitchCase(IReadOnlyList<Expression.Literal> Values, bool IsDefault, Block Body);
