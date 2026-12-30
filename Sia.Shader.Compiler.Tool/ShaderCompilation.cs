using System.Runtime.InteropServices;
using System.Text;
using Sia.Shader.Compiler.Model;
using Target = Sia.Shader.Artifacts.ShaderTarget;

namespace Sia.Shader.Compiler.Tool;

internal static class ShaderCompilation
{
    public static async Task RunAsync(BuildRequest request, CancellationToken cancellation)
    {
        var adjacent = request.Assembly is { } path ? Path.Combine(Path.GetDirectoryName(path)!, "Sia.Shader.dll") : null;
        var intrinsics = await File.ReadAllBytesAsync(request.Intrinsics ??
            (File.Exists(adjacent) ? adjacent : typeof(Gpu).Assembly.Location), cancellation);
        var cache = new ShaderCache(request, intrinsics);
        var inline = request.Sources == null ? null : new InlineShaders(request);
        if (inline != null && cache.TryReuse(inline, cancellation)) return;

        var image = inline == null ? await File.ReadAllBytesAsync(request.Assembly!, cancellation) : inline.Emit(cancellation);
        if (image == null && request.Entry == null && request.Renders.Count == 0) {
            ShaderCache.Clear(request);
            return;
        }
        try {
            await CompileAsync(request, image ?? throw new InvalidDataException("No inline shader entries found."),
                intrinsics, cache, inline?.Inputs, cancellation);
        }
        catch (ShaderCompilationException error) when (inline != null && error.Diagnostics.Count != 0) {
            throw new InvalidDataException(inline.Describe(error, image!), error);
        }
    }

    private static async Task CompileAsync(BuildRequest request, byte[] assembly, byte[] intrinsics,
        ShaderCache cache, InlineInputs? inputs, CancellationToken cancellation)
    {
        // Both arrays are private to this build and never written after emission.
        using var session = new CompilationSession(
            ImmutableCollectionsMarshal.AsImmutableArray(assembly),
            ImmutableCollectionsMarshal.AsImmutableArray(intrinsics));
        var frontend = session.Analyze();
        frontend.ThrowIfFailed();
        var programs = Select(frontend.Kernels, request).ToArray();
        if (programs.Length == 0) throw new InvalidDataException("No shader entries found in the implementation assembly.");
        Directory.CreateDirectory(request.Output);
        var temp = Directory.CreateDirectory(Path.Combine(request.Output, ".generate-" + Guid.NewGuid().ToString("N"))).FullName;
        try {
            var writer = new ShaderCatalogWriter(request.Graph);
            var linker = new ProgramLinker(session);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, entry, fragment) in programs) {
                cancellation.ThrowIfCancellationRequested();
                if (!names.Add(name)) throw new InvalidDataException($"Ambiguous program '{name}'. Select a qualified entry.");
                if (name == "Shaders") throw new InvalidDataException("Program 'Shaders' conflicts with the generated catalog class.");
                ArgumentWriter.Identifier(name);
                var fingerprint = request.Targets.Length == 0 ? null : session.GetIlDependencyFingerprint(entry, fragment);
                if (fingerprint != null && cache.TryReuse(name, fingerprint, fragment != null, out var source)) {
                    writer.Add(name, source);
                    continue;
                }
                var program = linker.Link(entry, fragment);
                var stages = new List<string>();
                foreach (var stage in program.Stages) {
                    var artifacts = new List<string>();
                    foreach (var target in request.Targets) {
                        cancellation.ThrowIfCancellationRequested();
                        var filename = ShaderCache.FileName(name, stage.Entry.Stage, target);
                        var code = fingerprint == null ? null : cache.ReuseArtifact(filename, fingerprint, target);
                        if (code == null) {
                            code = target switch {
                                Target.Wgsl => Encoding.UTF8.GetBytes(stage.WriteWgsl()),
                                Target.SpirV => stage.WriteSpirv(),
                                Target.Dxil => await DxcCompiler.CompileAsync(stage.WriteHlsl(), stage.Entry,
                                    temp, request.Dxc, cancellation),
                                _ => throw new ArgumentOutOfRangeException(nameof(target))
                            };
                            await File.WriteAllBytesAsync(Path.Combine(temp, filename), code, cancellation);
                            if (fingerprint != null) cache.Record(filename, fingerprint, target, code);
                        }
                        artifacts.Add(ShaderCatalogWriter.Artifact(name, stage.Entry, target, code, program.GetBindings(target)));
                    }
                    if (artifacts.Count != 0)
                        stages.Add("new ShaderSet(" + string.Join(",\n            ", artifacts) + ")");
                }
                source = writer.Write(name, program, stages);
                writer.Add(name, source);
                if (fingerprint != null) cache.Record(name, source);
            }
            var catalogPath = Path.Combine(request.Output, "Shaders.g.cs");
            var text = writer.ToString();
            cache.Save(temp, inputs, text, programs.Length);
            if (!File.Exists(catalogPath) || await File.ReadAllTextAsync(catalogPath, cancellation) != text)
                await File.WriteAllTextAsync(Path.Combine(temp, "Shaders.g.cs"), text, cancellation);
            cache.RemoveObsolete();
            File.Delete(Path.Combine(request.Output, "NoShaders.cache"));
            foreach (var file in Directory.EnumerateFiles(temp).OrderBy(static f => f.EndsWith(".cs", StringComparison.Ordinal))) {
                var destination = Path.Combine(request.Output, Path.GetFileName(file));
                File.Move(file, destination, overwrite: true);
            }
        }
        finally {
            Directory.Delete(temp, recursive: true);
        }
    }

    private static IEnumerable<(string Name, ShaderKernel Entry, ShaderKernel? Fragment)> Select(
        IReadOnlyList<ShaderKernel> kernels, BuildRequest request)
    {
        ShaderKernel Find(string name, ShaderStage stage)
        {
            var matches = kernels.Where(k => (k.QualifiedName == name || k.Name == name) && k.Stage == stage).ToArray();
            return matches.Length == 1 ? matches[0]
                : throw new ArgumentException($"Expected one {stage} entry for '{name}', found {matches.Length}.");
        }
        if (request.Entry is { } entry) {
            var kernel = Find(entry, ShaderStage.Compute);
            yield return (kernel.Name, kernel, null);
        }
        else {
            foreach (var kernel in kernels.Where(k => k.Stage == ShaderStage.Compute))
                yield return (kernel.Name, kernel, null);
        }
        foreach (var (name, vertex, fragment) in request.Renders)
            yield return (name, Find(vertex, ShaderStage.Vertex), Find(fragment, ShaderStage.Fragment));
        if (request.Renders.Count == 0 && request.Entry is null && kernels.Any(k => k.Stage != ShaderStage.Compute)) {
            var vertices = kernels.Where(k => k.Stage == ShaderStage.Vertex).ToArray();
            var fragments = kernels.Where(k => k.Stage == ShaderStage.Fragment).ToArray();
            if (vertices.Length != 1 || fragments.Length != 1)
                throw new ArgumentException("Select render pairs with SiaShaderRender items or repeated --render Name=Type.Vertex,Type.Fragment.");
            yield return ("Render", vertices[0], fragments[0]);
        }
    }
}
