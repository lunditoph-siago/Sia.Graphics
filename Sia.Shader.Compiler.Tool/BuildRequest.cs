using Target = Sia.Shader.Artifacts.ShaderTarget;

namespace Sia.Shader.Compiler.Tool;

internal sealed record BuildRequest(string? Assembly, string? Sources, string Output, Target[] Targets, bool Graph,
    string? Dxc, string? Intrinsics, string? Entry, IReadOnlyList<(string Name, string Vertex, string Fragment)> Renders)
{
    internal static BuildRequest Parse(string[] args)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var renders = new List<(string Name, string Vertex, string Fragment)>();
        var graph = false;
        var declarations = false;
        for (var i = 0; i < args.Length; i++) {
            var name = args[i];
            if (name == "--graph") {
                graph = true;
                continue;
            }
            if (name == "--declarations") {
                declarations = true;
                continue;
            }
            if (name == "--render") {
                if (++i >= args.Length || args[i].Split('=') is not [var program, var pair]
                    || pair.Split(',') is not [var vertex, var fragment])
                    throw new ArgumentException("Expected --render Name=Type.Vertex,Type.Fragment.");
                renders.Add((program, vertex, fragment));
                continue;
            }
            if (name is not ("--assembly" or "--sources" or "--output" or "--targets" or "--dxc" or "--intrinsics" or "--entry")
                || ++i >= args.Length || string.IsNullOrWhiteSpace(args[i]) || !values.TryAdd(name, args[i]))
                throw new ArgumentException($"Missing value, unknown or duplicate argument '{name}'.");
        }
        if (values.TryGetValue("--assembly", out var assembly) == values.TryGetValue("--sources", out var sources)
            || !values.TryGetValue("--output", out var output))
            throw new ArgumentException("Expected (--assembly Kernels.dll | --sources inputs.rsp) --output <directory> [--targets wgsl,spirv,dxil] [--graph] [--entry Type.Method] [--render Name=Type.Vertex,Type.Fragment]... [--dxc path] [--intrinsics Sia.Shader.dll].");
        var defaults = OperatingSystem.IsWindows() ? "wgsl,spirv,dxil" : "wgsl,spirv";
        var targets = values.GetValueOrDefault("--targets", defaults).Split(',', StringSplitOptions.TrimEntries)
            .Select(static name => name.ToLowerInvariant() switch {
                "wgsl" => Target.Wgsl,
                "spirv" => Target.SpirV,
                "dxil" => Target.Dxil,
                _ => throw new ArgumentException($"Unknown shader target '{name}'.")
            }).Distinct().ToArray();
        return new(assembly == null ? null : Path.GetFullPath(assembly), sources, Path.GetFullPath(output), declarations ? [] : targets, graph,
            values.GetValueOrDefault("--dxc"), values.GetValueOrDefault("--intrinsics"),
            values.GetValueOrDefault("--entry"), renders);
    }
}
