using Sia.Shader.Compiler.Translation.IR;
using Sia.Shader.Compiler.Translation.IR.ControlFlow;
using Sia.Shader.Compiler.Translation.Valid;

namespace Sia.Shader.Compiler.Translation.Front;

public interface ICanonicalModuleSource
{
    public Module Declarations { get; }
    public bool UsesNativeValidation { get; }

    public IReadOnlyDictionary<string, ControlFlowFunction>? NativeGraphs { get; }

    public void ValidateDeclarations();

    public CanonicalGraphImport ReadGraph(ShaderFunction function);

    public void ValidateGraph(ControlFlowFunction graph);
}

public readonly record struct CanonicalGraphImport(
    ControlFlowFunction? Graph,
    string? DeferredFeature = null,
    bool IsNative = false);

public sealed class StructuredModuleSource(Module declarations) : ICanonicalModuleSource
{
    public Module Declarations { get; } = declarations ?? throw new ArgumentNullException(nameof(declarations));
    public bool UsesNativeValidation => false;
    public IReadOnlyDictionary<string, ControlFlowFunction>? NativeGraphs => null;

    public void ValidateDeclarations() => ModuleValidator.Validate(Declarations);

    public CanonicalGraphImport ReadGraph(ShaderFunction function) => ReadGraph(function, Declarations);

    public void ValidateGraph(ControlFlowFunction graph) { }

    public static CanonicalGraphImport ReadGraph(ShaderFunction function, Module declarations)
        => StructuredControlFlowReader.TryRead(function, declarations, out var graph, out var deferred)
            ? new(graph)
            : new(null, deferred);
}

public sealed class NativeModuleSource(
    Module declarations,
    IReadOnlyDictionary<string, ControlFlowFunction>? graphs,
    Action<ControlFlowFunction, Module> validateGraph) : ICanonicalModuleSource
{
    private readonly Action<ControlFlowFunction, Module> _validateGraph =
        validateGraph ?? throw new ArgumentNullException(nameof(validateGraph));

    public Module Declarations { get; } = declarations ?? throw new ArgumentNullException(nameof(declarations));
    public bool UsesNativeValidation => true;
    public IReadOnlyDictionary<string, ControlFlowFunction>? NativeGraphs { get; } = graphs;

    public void ValidateDeclarations()
    {
        if (NativeGraphs is { } graphs) {
            ModuleValidator.ValidateNative(Declarations, graphs);
        }
        else {
            ModuleValidator.ValidateNative(Declarations);
        }
    }

    public CanonicalGraphImport ReadGraph(ShaderFunction function)
        => NativeGraphs?.TryGetValue(function.Name, out var graph) == true
            ? new(graph.Copy(), IsNative: true)
            : StructuredModuleSource.ReadGraph(function, Declarations);

    public void ValidateGraph(ControlFlowFunction graph) => _validateGraph(graph, Declarations);
}
