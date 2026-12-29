namespace Sia.Shader.Compiler.Diagnostics;

internal static class AtomicElementRule
{
    // Use the declared CLR type. The shader scalar has already lost enum identity.
    internal static bool Supports(string element) => element is "System.Int32" or "System.UInt32";

    // Match the open declaration so different overloads, including generic helpers, have distinct sites.
    internal static string CallerKey(string method, int arity, IEnumerable<string> parameters)
        => $"{method}`{arity}({string.Join(",", parameters)})";

    internal static CompilationDiagnostic Error(IntrinsicKind operation, string element, string method, int ilOffset)
        => new(CompilationDiagnosticIds.InvalidAtomicElement, CompilationDiagnosticSeverity.Error,
            $"StorageBuffer<{element}>.{operation} requires an element type of int or uint.", method, ilOffset);
}
