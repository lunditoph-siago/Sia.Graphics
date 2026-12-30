namespace Sia.Shader.Compiler.Wgsl.Preprocessing;

public static class WgslPreprocessor
{
    public static WgslProcessResult Process(
        string source,
        IReadOnlyDictionary<string, string>? shaderDefs,
        WgslImportResolver importResolver) =>
        ProcessWithContext(source, WgslCompilationContext.FromDefinitions(shaderDefs), importResolver);

    public static WgslProcessResult ProcessWithContext(
        string source,
        WgslCompilationContext? context,
        WgslImportResolver importResolver)
    {
        var diagnostics = new List<WgslDiagnostic>();

        var modules = WgslModuleGraph.BuildAndSort("main", source, importResolver, diagnostics, context);
        return Combine(modules, context, diagnostics);
    }

    private static WgslProcessResult Combine(
        List<WgslModuleNode> modules,
        WgslCompilationContext? context,
        List<WgslDiagnostic> diagnostics)
    {
        if (diagnostics.Any(d => d.Severity == WgslDiagnosticSeverity.Error)) {
            return WgslProcessResult.Failure(diagnostics);
        }

        var combined = WgslSourceCombiner.Combine(modules);

        return new WgslProcessResult {
            CombinedSource = combined,
            Diagnostics = diagnostics,
            ContextFingerprint = (context ?? WgslCompilationContext.Empty).Fingerprint
        };
    }

    public static WgslProcessResult ProcessFile(
        string filePath,
        IReadOnlyDictionary<string, string>? shaderDefs) =>
        ProcessFileWithContext(filePath, WgslCompilationContext.FromDefinitions(shaderDefs));

    public static WgslProcessResult ProcessFileWithContext(
        string filePath,
        WgslCompilationContext? context)
    {
        var fullPath = Path.GetFullPath(filePath);
        if (!File.Exists(fullPath)) {
            var name = Path.IsPathRooted(filePath) ? Path.GetFileName(fullPath) : filePath;
            return WgslProcessResult.Failure(
            [
                new WgslDiagnostic(
                    WgslDiagnosticSeverity.Error,
                    $"File not found: '{name}'", 0, name)
            ]);
        }

        var source = File.ReadAllText(fullPath);
        var resolver = new WgslFileSystemImportResolver(Path.GetDirectoryName(fullPath)!, context);
        var diagnostics = new List<WgslDiagnostic>();
        var modules = WgslModuleGraph.BuildAndSort("main", source, fullPath, resolver.Resolve, diagnostics, context);
        return Combine(modules, context, diagnostics);
    }
}
