namespace Sia.Shader.Compiler.Wgsl.Preprocessing;

internal readonly record struct WgslResolvedImport(
    string Name,
    string? Source,
    string? Path = null,
    string? Error = null);

public static class WgslModuleGraph
{
    public static List<WgslModuleNode> BuildAndSort(
        string entryName,
        string entrySource,
        WgslImportResolver importResolver,
        List<WgslDiagnostic> diagnostics,
        WgslCompilationContext? context = null)
        => BuildAndSort(
            entryName, entrySource, null,
            (path, importer) => new(path, importResolver(path, importer)),
            diagnostics, context);

    internal static List<WgslModuleNode> BuildAndSort(
        string entryName,
        string entrySource,
        string? entryPath,
        Func<string, string, WgslResolvedImport> resolve,
        List<WgslDiagnostic> diagnostics,
        WgslCompilationContext? context)
    {
        var registry = new Dictionary<string, WgslModuleNode>(
            entryPath is null ? StringComparer.Ordinal : WgslFileSystemImportResolver.PathComparer);
        var entry = Build(entryName, entrySource, entryPath);
        if (HasErrors(diagnostics)) return [];
        return TopologicalSort(entry, diagnostics);

        WgslModuleNode Build(string name, string source, string? path)
        {
            // Files have a stable identity before parsing. Virtual imports can declare theirs in the source.
            if (path is not null && registry.TryGetValue(path, out var cached)) return cached;

            source = WgslConditionalCompiler.CompileModule(source, context, diagnostics, name);
            var directives = WgslDirectiveParser.Parse(source);
            var canonicalName = directives.ImportPath ?? name;
            if (path is null && registry.TryGetValue(canonicalName, out var existing)) return existing;

            var node = new WgslModuleNode(canonicalName, source);
            registry.Add(path ?? canonicalName, node);
            foreach (var import in directives.Imports) {
                var resolved = resolve(import.Path, path ?? node.Name);
                if (resolved.Source is null) {
                    diagnostics.Add(new(
                        WgslDiagnosticSeverity.Error,
                        resolved.Error ?? $"Import not found: '{resolved.Name}'",
                        import.Line,
                        name));
                    continue;
                }

                var dependency = Build(resolved.Name, resolved.Source, resolved.Path);
                if (!node.Dependencies.Contains(dependency)) node.Dependencies.Add(dependency);
            }
            return node;
        }
    }

    private static List<WgslModuleNode> TopologicalSort(
        WgslModuleNode root,
        List<WgslDiagnostic> diagnostics)
    {
        var result = new List<WgslModuleNode>();
        var visited = new HashSet<WgslModuleNode>();
        var inStack = new HashSet<WgslModuleNode>();

        Visit(root, visited, inStack, result, diagnostics);

        return result;
    }

    private static void Visit(
        WgslModuleNode node,
        HashSet<WgslModuleNode> visited,
        HashSet<WgslModuleNode> inStack,
        List<WgslModuleNode> result,
        List<WgslDiagnostic> diagnostics)
    {
        if (visited.Contains(node)) {
            return;
        }

        if (inStack.Contains(node)) {
            diagnostics.Add(new WgslDiagnostic(
                WgslDiagnosticSeverity.Error,
                $"Circular dependency involving module '{node.Name}'",
                0, node.Name));
            return;
        }

        inStack.Add(node);

        foreach (var dep in node.Dependencies) {
            Visit(dep, visited, inStack, result, diagnostics);
        }

        inStack.Remove(node);
        visited.Add(node);
        result.Add(node);
    }

    private static bool HasErrors(List<WgslDiagnostic> diagnostics) =>
        diagnostics.Any(d => d.Severity == WgslDiagnosticSeverity.Error);
}
