namespace Sia.Shader.Compiler.Diagnostics;

public static class AtomicElementRule
{
    public static bool Supports(string element) => element is "System.Int32" or "System.UInt32";

    public static CompilationDiagnostic Error(AtomicDiagnostic atomic, string method, int ilOffset)
        => new(CompilationDiagnosticIds.InvalidAtomicElement, CompilationDiagnosticSeverity.Error,
            $"StorageBuffer<{atomic.Element}>.{atomic.Operation} requires an element type of int or uint.",
            method, ilOffset) { Atomic = atomic };
}
