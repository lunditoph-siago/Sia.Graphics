using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Module = Sia.Shader.Compiler.Translation.IR.Module;
using Sia.Shader.Compiler.Legalization;
using Sia.Shader.Compiler.Metadata;
using Sia.Shader.Compiler.Model;
using Sia.Shader.Compiler.Translation;
using Sia.Shader.Compiler.Translation.Analysis;
using Sia.Shader.Compiler.Translation.Front;
using Sia.Shader.Compiler.Translation.IR;
using Sia.Shader.Compiler.Translation.IR.ControlFlow;
using Sia.Shader.Compiler.Translation.Legalization;
using Sia.Shader.Compiler.Translation.Proc;
using Sia.Shader.Compiler.Translation.Valid;

namespace Sia.Shader.Compiler.IL;

internal sealed partial class RuntimeShaderLowering(PEReader pe, MetadataReader metadata, CilCallResolver calls)
{
    private readonly Module _module = new();
    private readonly Dictionary<(int Method, string Instance), List<ShaderFunction>> _helpers = [];
    private readonly HashSet<int> _activeHelpers = [];
    private readonly Dictionary<IntrinsicKind, Expression> _builtins = [];
    private readonly Dictionary<string, ShaderType.Structure> _structures = [];
    private readonly Dictionary<(uint? Location, bool Flat), Expression.Reference> _outputs = [];
    private readonly Dictionary<(uint Location, bool Flat), Expression> _inputs = [];
    private ShaderFunction _entry = null!;
    private bool _hasAwait;
    private int _next;
    private sealed record Value(Expression Expression, bool Place = false, bool ArgumentSlot = false);
    private static InvalidDataException Error(int offset, string message) =>
        new($"Runtime shader lowering at IL_{offset:x4}: {message}");
    private string Name(string prefix) => "sia_" + prefix + "_" + _next++;
    private static ShaderType ValueType(Expression expression) => expression.Type is ShaderType.Pointer p ? p.Base : expression.Type;
    private static Expression.Reference Place(string name, ShaderType type) => new(name, new ShaderType.Pointer(type, AddressSpace.Function));
    private static Expression Zero(ShaderType type) => new Expression.Construct(type, []);

    internal static CanonicalModule Prepare(ReadOnlyMemory<byte> assemblyImage, ReadOnlyMemory<byte> intrinsicImage,
        ShaderKernel kernel, KernelAbiLayout layout)
    {
        return Prepare(ReadCanonical(assemblyImage, intrinsicImage, kernel, layout));
    }

    internal static CanonicalModule Prepare(CompilationSession session, ShaderKernel kernel, KernelAbiLayout layout)
        => Prepare(ReadCanonical(session.Reader, session.Intrinsics, kernel, layout));

    private static CanonicalModule Prepare(CanonicalModule frontend)
    {
        var source = new NativeModuleSource(frontend.Declarations, frontend.Functions,
            static (graph, input) => ControlFlowVerifier.Validate(graph, input));
        var canonical = CanonicalShaderPipeline.Prepare(source);
        canonical = TargetHelperLowering.Run(canonical, additionalHelpers: StructurePromotion.Helpers(canonical));
        StructurePromotion.Run(canonical);
        canonical = CanonicalReferenceLowering.Run(canonical);
        return CanonicalControlFlowRegions.Run(canonical);
    }

    internal static bool TryPrepareDirectOutput(CanonicalModule module)
    {
        if (module.DeferredFunctions.Count != 0 || module.Functions.Values.Any(static graph =>
            graph.Signature.Stage is not (null or ShaderStage.Compute) || graph.Loops.Count != 0
            || graph.SelectionMerges.Values.Any(static merge => !merge.HasValue)
            || graph.Blocks.Any(static block => block.Terminator is not (ControlFlowTerminator.Branch
                or ControlFlowTerminator.Conditional or ControlFlowTerminator.Return)))) return false;

        foreach (var graph in module.Functions.Values) {
            if (graph.Blocks is not [{ Terminator: ControlFlowTerminator.Branch jump } entry,
                { Parameters.Count: 0, Terminator: ControlFlowTerminator.Return } body]
                || entry.Id != graph.Entry || jump.Edge.Target != body.Id) continue;
            entry.Instructions.AddRange(body.Instructions);
            entry.Terminator = body.Terminator;
            graph.Blocks.RemoveAt(1);
        }
        return true;
    }

    internal static CanonicalModule ReadCanonical(ReadOnlyMemory<byte> assemblyImage, ReadOnlyMemory<byte> intrinsicImage,
        ShaderKernel kernel, KernelAbiLayout layout)
    {
        using var stream = new MemoryStream(assemblyImage.ToArray(), writable: false);
        using var pe = new PEReader(stream, PEStreamOptions.PrefetchEntireImage);
        using var intrinsics = IntrinsicCatalog.Open(intrinsicImage);
        return ReadCanonical(pe, intrinsics, kernel, layout);
    }

    private static CanonicalModule ReadCanonical(PEReader pe, IntrinsicCatalog intrinsics,
        ShaderKernel kernel, KernelAbiLayout layout)
    {
        var metadata = pe.GetMetadataReader();
        var lowering = new RuntimeShaderLowering(pe, metadata, new CilCallResolver(metadata, intrinsics));
        return lowering.ReadCanonical(kernel, layout);
    }

    private CanonicalModule ReadCanonical(ShaderKernel kernel, KernelAbiLayout layout)
    {
        LowerEntryPoint(kernel, layout);
        var graphs = ReadGraphs();
        var canonical = new CanonicalModule(_module, graphs, new Dictionary<string, string>(),
            ControlFlowAnalysis.EntryFunctions(_module, graphs));
        CallEffectPropagation.Run(canonical);
        ModuleValidator.Validate(canonical, native: true);
        if (_hasAwait || _continuation is not null)
            UniformityAnalysis.Validate(canonical.Declarations, canonical.Functions);
        return canonical;
    }

    private static ShaderType Type(ShaderScalarType type) => type switch {
        ShaderScalarType.Boolean => ShaderType.Bool,
        ShaderScalarType.Int32 => ShaderType.I32,
        ShaderScalarType.UInt32 => ShaderType.U32,
        ShaderScalarType.Float32 => ShaderType.F32,
        ShaderScalarType.Int32x2 => new ShaderType.Vector(2, ShaderType.I32),
        ShaderScalarType.Int32x3 => new ShaderType.Vector(3, ShaderType.I32),
        ShaderScalarType.Int32x4 => new ShaderType.Vector(4, ShaderType.I32),
        ShaderScalarType.UInt32x2 => new ShaderType.Vector(2, ShaderType.U32),
        ShaderScalarType.UInt32x3 => new ShaderType.Vector(3, ShaderType.U32),
        ShaderScalarType.UInt32x4 => new ShaderType.Vector(4, ShaderType.U32),
        ShaderScalarType.Float32x2 => new ShaderType.Vector(2, ShaderType.F32),
        ShaderScalarType.Float32x3 => new ShaderType.Vector(3, ShaderType.F32),
        ShaderScalarType.Float32x4 => new ShaderType.Vector(4, ShaderType.F32),
        _ => throw Error(0, $"Unsupported runtime value type {type}.")
    };
    private ShaderType Type(KernelType type)
    {
        var result = type.Name switch {
            "System.Void" => new ShaderType.Void(),
            "System.Boolean" => ShaderType.Bool,
            "System.Int32" => ShaderType.I32,
            "System.UInt32" => ShaderType.U32,
            "System.Single" => ShaderType.F32,
            MetadataNames.k_Texture2DName => new ShaderType.Image(ImageDimension.D2, ShaderType.F32),
            MetadataNames.k_Texture2DArrayName => new ShaderType.Image(ImageDimension.D2, ShaderType.F32, Arrayed: true),
            MetadataNames.k_SamplerName => new ShaderType.Sampler(),
            MetadataNames.k_UInt3Name => new ShaderType.Vector(3, ShaderType.U32),
            _ when type.Name.StartsWith("Sia.Math.", StringComparison.Ordinal) => MathType(type.Name[9..]),
            "System.Byte" or "System.UInt16" => ShaderType.U32,
            "System.SByte" or "System.Int16" => ShaderType.I32,
            _ when _structures.TryGetValue(type.Key, out var structure) => structure,
            _ => LocalType(type)
        };
        return type.IsByReference ? new ShaderType.Pointer(result, AddressSpace.Function) : result;
    }
    private static ShaderType MathType(string name)
    {
        ShaderType.Scalar component; string dimensions;
        if (name.StartsWith("float", StringComparison.Ordinal)) { component = ShaderType.F32; dimensions = name[5..]; }
        else if (name.StartsWith("uint", StringComparison.Ordinal)) { component = ShaderType.U32; dimensions = name[4..]; }
        else if (name.StartsWith("int", StringComparison.Ordinal)) { component = ShaderType.I32; dimensions = name[3..]; }
        else if (name.StartsWith("bool", StringComparison.Ordinal)) { component = ShaderType.Bool; dimensions = name[4..]; }
        else throw Error(0, $"Unsupported math type {name}.");
        if (dimensions.Length == 1 && dimensions[0] is >= '2' and <= '4') return new ShaderType.Vector(dimensions[0] - '0', component);
        if (dimensions is [>= '2' and <= '4' and var rows, 'x', >= '2' and <= '4' and var columns] && component == ShaderType.F32)
            return new ShaderType.Matrix(columns - '0', rows - '0', component);
        throw Error(0, $"Unsupported math shape {name}.");
    }
    private static Expression Convert(Expression value, ShaderType type, bool bitcast = false)
    {
        if (value.Type == type) return value;
        if (type == ShaderType.Bool) return Truth(value);
        if (value.Type == ShaderType.Bool && type is ShaderType.Scalar scalar) {
            Expression one = scalar.Kind == ScalarKind.Uint ? Expression.U32(1) : scalar.Kind == ScalarKind.Sint ? Expression.I32(1) : new Expression.Literal(1f, scalar);
            return new Expression.Select(value, one, Zero(type));
        }
        return new Expression.Convert(type, value, bitcast);
    }
    private Value Snapshot(Expression expression, Block body)
    {
        var name = Name("value");
        body.Statements.Add(new Statement.Declare(name, expression.Type, expression, false));
        return new(new Expression.Reference(name, expression.Type));
    }
    private Expression Read(Value value, Block body)
    {
        if (!value.Place) return value.Expression;
        var type = ValueType(value.Expression);
        if (type is ShaderType.Atomic atomic) return Snapshot(new Expression.Call("atomicLoad", [Address(value.Expression)], atomic.Component, CallBinding.Builtin), body).Expression;
        return Snapshot(new Expression.Load(value.Expression), body).Expression;
    }
    private static Expression Address(Expression place) => new Expression.Unary("&", place, Pointer(place, ValueType(place)));

}
