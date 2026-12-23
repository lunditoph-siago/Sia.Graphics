using System.Text;
using Sia.Shader.Compiler.Model;
using Target = Sia.Shader.Artifacts.ShaderTarget;

namespace Sia.Shader.Compiler.Tool;

internal static class ShaderCompilation
{
    internal static async Task RunAsync(BuildRequest request, CancellationToken cancellation)
    {
        var assembly = await File.ReadAllBytesAsync(request.Assembly, cancellation);
        var intrinsics = await File.ReadAllBytesAsync(request.Intrinsics ??
            Path.Combine(Path.GetDirectoryName(request.Assembly)!, "Sia.Shader.dll"), cancellation);
        var frontend = new CilFrontend().Analyze(assembly, intrinsics);
        frontend.ThrowIfFailed();
        var programs = Select(frontend.Kernels, request).ToArray();
        if (programs.Length == 0) throw new InvalidDataException("No shader entries found in the implementation assembly.");
        Directory.CreateDirectory(request.Output);
        var temp = Directory.CreateDirectory(Path.Combine(request.Output, ".generate-" + Guid.NewGuid().ToString("N"))).FullName;
        try {
            var writer = new ShaderCatalogWriter();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, entry, fragment) in programs) {
                if (!names.Add(name)) throw new InvalidDataException($"Ambiguous program '{name}'. Select a qualified entry.");
                ArgumentWriter.Identifier(name);
                var program = PortableProgram.Compile(assembly, intrinsics, entry, fragment);
                var stages = new List<string>();
                foreach (var stage in program.Stages) {
                    var artifacts = new List<string>();
                    foreach (var target in request.Targets) {
                        cancellation.ThrowIfCancellationRequested();
                        var code = target switch {
                            Target.Wgsl => Encoding.UTF8.GetBytes(stage.WriteWgsl()),
                            Target.SpirV => stage.WriteSpirv(),
                            Target.Dxil => await DxcCompiler.CompileAsync(stage.WriteHlsl(), stage.Entry,
                                temp, request.Dxc, cancellation),
                            _ => throw new ArgumentOutOfRangeException(nameof(target))
                        };
                        var extension = target == Target.SpirV ? "spv" : target.ToString().ToLowerInvariant();
                        var filename = $"{name}.{stage.Entry.Stage}.{extension}";
                        await File.WriteAllBytesAsync(Path.Combine(temp, filename), code, cancellation);
                        artifacts.Add(ShaderCatalogWriter.Artifact(name, stage.Entry, target, code, program.GetBindings(target)));
                    }
                    stages.Add("new ShaderSet(" + string.Join(",\n            ", artifacts) + ")");
                }
                writer.Add(name, program, stages, request.Graph);
            }
            await File.WriteAllTextAsync(Path.Combine(temp, "Shaders.g.cs"), writer.ToString(), cancellation);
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
        else if (request.Render is null) {
            foreach (var kernel in kernels.Where(k => k.Stage == ShaderStage.Compute))
                yield return (kernel.Name, kernel, null);
        }
        if (request.Render is { } render) {
            if (render.Split(['=', ',']) is not [var name, var vertex, var fragment])
                throw new ArgumentException("Expected --render Name=Type.Vertex,Type.Fragment.");
            yield return (name, Find(vertex, ShaderStage.Vertex), Find(fragment, ShaderStage.Fragment));
        }
        else if (request.Entry is null && kernels.Any(k => k.Stage != ShaderStage.Compute)) {
            var vertices = kernels.Where(k => k.Stage == ShaderStage.Vertex).ToArray();
            var fragments = kernels.Where(k => k.Stage == ShaderStage.Fragment).ToArray();
            if (vertices.Length != 1 || fragments.Length != 1)
                throw new ArgumentException("Select the render pair with --render Name=Type.Vertex,Type.Fragment.");
            yield return ("Render", vertices[0], fragments[0]);
        }
    }
}
