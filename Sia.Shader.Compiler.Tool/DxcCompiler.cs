using System.Diagnostics;
using System.Runtime.InteropServices;
using Sia.Shader.Layout;

namespace Sia.Shader.Compiler.Tool;

internal static class DxcCompiler
{
    internal static string LocalPath { get; } = FindExecutable();

    private static string FindExecutable()
    {
        var host = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
        var bundled = Path.Combine(AppContext.BaseDirectory, "dxc", host, "dxc.exe");
        return OperatingSystem.IsWindows() && File.Exists(bundled)
            ? bundled : Path.Combine(AppContext.BaseDirectory, "dxc.exe");
    }

    internal static async Task<byte[]> CompileAsync(string source, ShaderEntry entry, string directory,
        string? executable, CancellationToken cancellation)
    {
        var profile = entry.Stage switch {
            ShaderStage.Compute => "cs_6_0",
            ShaderStage.Vertex => "vs_6_0",
            ShaderStage.Fragment => "ps_6_0",
            _ => throw new NotSupportedException(entry.Stage.ToString())
        };
        var input = Path.Combine(directory, "source.hlsl");
        var output = Path.ChangeExtension(input, ".dxil");
        await File.WriteAllTextAsync(input, source, cancellation);
        var start = new ProcessStartInfo(executable ?? (File.Exists(LocalPath) ? LocalPath : "dxc")) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true,
            ArgumentList = { "-T", profile, "-E", entry.Name, "-Fo", output, input }
        };
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Failed to start DXC.");
        var diagnostics = process.StandardError.ReadToEndAsync(cancellation);
        try {
            await process.WaitForExitAsync(cancellation);
        }
        catch (OperationCanceledException) {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            throw;
        }
        var messages = await diagnostics;
        if (process.ExitCode != 0) throw new InvalidDataException($"DXC failed for {entry.Name}: {messages}");
        if (messages.Length != 0) Console.Error.WriteLine(messages);
        var bytes = await File.ReadAllBytesAsync(output, cancellation);
        File.Delete(input);
        File.Delete(output);
        return bytes;
    }
}
