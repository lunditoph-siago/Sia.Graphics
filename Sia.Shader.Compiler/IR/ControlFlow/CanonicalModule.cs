namespace Sia.Shader.Compiler.Translation.IR.ControlFlow;

public sealed record CanonicalModule(Module Declarations,
    IReadOnlyDictionary<string, ControlFlowFunction> Functions,
    IReadOnlyDictionary<string, string> DeferredFunctions,
    IReadOnlySet<string> EntryFunctions);
