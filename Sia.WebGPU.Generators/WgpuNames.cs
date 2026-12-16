namespace Sia.WebGPU.Generators;

internal static class WgpuNames
{
    public const string HeaderFileName = "webgpu.h";
    public const string NewLine = "\n";

    public static bool IsInteropFunction(string name) =>
        name.StartsWith("siaWgpu", StringComparison.Ordinal);
}
