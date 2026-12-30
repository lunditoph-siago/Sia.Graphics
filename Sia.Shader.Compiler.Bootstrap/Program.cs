using System.Diagnostics;
using System.Text.Json;

if (args is [] or ["--help" or "-h" or "help"]) {
    Console.WriteLine("dotnet shader install [--dotnet <path>] [--source <feed>]...");
    Console.WriteLine("dotnet shader bootstrap [--dotnet <path>]");
    return 0;
}

try {
    var install = args[0] switch {
        "install" => true,
        "bootstrap" => false,
        _ => throw new ArgumentException($"Unknown command '{args[0]}'.")
    };
    var dotnet = "dotnet";
    var sources = new List<string>();
    for (var i = 1; i < args.Length; i += 2) {
        var option = args[i];
        if (i + 1 == args.Length || string.IsNullOrWhiteSpace(args[i + 1]) || args[i + 1].StartsWith("--", StringComparison.Ordinal))
            throw new ArgumentException($"Missing value for '{option}'.");
        switch (option) {
            case "--dotnet":
                dotnet = args[i + 1];
                break;
            case "--source" when install:
                sources.Add(args[i + 1]);
                break;
            default:
                throw new ArgumentException($"Unknown option '{option}'.");
        }
    }

    var tools = AppContext.BaseDirectory;
    var probe = new ProcessStartInfo(dotnet) {
        UseShellExecute = false, RedirectStandardOutput = true,
        Environment = { ["DOTNET_NOLOGO"] = "1" },
        ArgumentList = { "msbuild", Path.Combine(tools, "SdkLocation.targets"), "-nologo", "-getProperty:ManifestRoot" }
    };
    using var query = Process.Start(probe) ?? throw new InvalidOperationException("Cannot locate the .NET SDK.");
    var root = (await query.StandardOutput.ReadToEndAsync()).Trim();
    await query.WaitForExitAsync();
    if (query.ExitCode != 0 || !Path.IsPathFullyQualified(root) || root.Contains('\n'))
        throw new InvalidOperationException($"Select a .NET 11 or later SDK with a workload directory. {root}");

    using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(tools, "WorkloadManifest.json")));
    var version = manifest.RootElement.GetProperty("version").GetString()!;
    var directory = Path.Combine(root, "sia.shader.compiler.workload", version);
    Directory.CreateDirectory(directory);
    // Expose the manifest to MSBuild only after its targets are in place.
    foreach (var name in new[] { "WorkloadManifest.targets", "WorkloadManifest.json" }) {
        var temporary = Path.Combine(directory, Path.GetRandomFileName());
        try {
            File.Copy(Path.Combine(tools, name), temporary);
            File.Move(temporary, Path.Combine(directory, name), overwrite: true);
        }
        finally {
            File.Delete(temporary);
        }
    }
    Console.WriteLine($"Registered shader-tools {version} for SDK {Path.GetFileName(root)}.");
    if (!install) return 0;

    var start = new ProcessStartInfo(dotnet) {
        UseShellExecute = false,
        ArgumentList = { "workload", "install", "shader-tools", "--skip-manifest-update" }
    };
    foreach (var source in sources) {
        start.ArgumentList.Add("--source");
        start.ArgumentList.Add(source);
    }
    using var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot run dotnet workload install.");
    await process.WaitForExitAsync();
    return process.ExitCode;
}
catch (Exception error) {
    Console.Error.WriteLine(error.Message);
    return 1;
}
