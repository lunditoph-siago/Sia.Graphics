namespace Sia.Shader.Compiler.Wgsl.Preprocessing;

internal sealed class WgslFileSystemImportResolver(string rootDir, WgslCompilationContext? context)
{
    public static StringComparer PathComparer { get; } =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private readonly Dictionary<string, string?> _cache = new(PathComparer);
    private Dictionary<string, List<string>>? _modules;

    public WgslResolvedImport Resolve(string importPath, string importerPath)
    {
        string path;
        if (importPath.StartsWith('"')) {
            if (importPath.Length <= 2 || !importPath.EndsWith('"')) {
                return new(importPath, null, Error: "Expected a quoted file path.");
            }

            path = Path.GetFullPath(importPath[1..^1], Path.GetDirectoryName(importerPath)!);
            importPath = $"\"{RelativeName(path)}\"";
        }
        else {
            _modules ??= BuildModuleRegistry();
            if (!_modules.TryGetValue(importPath, out var files)) return new(importPath, null);
            if (files.Count > 1) {
                var names = files.Select(RelativeName).Order(StringComparer.Ordinal);
                return new(importPath, null, Error: $"Ambiguous module '{importPath}': {string.Join(", ", names)}");
            }
            path = files[0];
        }

        if (!_cache.TryGetValue(path, out var source)) {
            source = File.Exists(path) ? File.ReadAllText(path) : null;
            _cache.Add(path, source);
        }
        return new(importPath, source, path);
    }

    private string RelativeName(string path)
    {
        var relative = Path.GetRelativePath(rootDir, path);
        return Path.IsPathRooted(relative) ? Path.GetFileName(path) : relative.Replace(Path.DirectorySeparatorChar, '/');
    }

    private Dictionary<string, List<string>> BuildModuleRegistry()
    {
        var modules = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        try {
            foreach (var path in Directory.EnumerateFiles(rootDir, "*.wgsl", SearchOption.AllDirectories)) {
                try {
                    var source = File.ReadAllText(path);
                    if (!source.Contains("#define_import_path", StringComparison.Ordinal)) continue;

                    // Only active declarations participate. Report diagnostics when a module is imported.
                    var active = WgslConditionalCompiler.CompileModule(source, context, [], RelativeName(path));
                    if (WgslDirectiveParser.Parse(active).ImportPath is not { } name) continue;
                    if (!modules.TryGetValue(name, out var files)) modules.Add(name, files = []);
                    files.Add(path);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
                    // One unreadable file must not hide the other modules.
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
            // Keep modules found before directory enumeration failed.
        }
        return modules;
    }
}
