using System.Collections.Immutable;

namespace Sia.Shader.Compiler.Spirv;

public sealed record SpirvTarget
{
    public static SpirvTarget Default { get; } = new();
    public string Environment { get; init; } = "vulkan1.2";
    public uint Version { get; init; } = 0x00010500;
    public ImmutableHashSet<uint>? AllowedCapabilities { get; init; }
    public ImmutableHashSet<string>? AllowedExtensions { get; init; }

    internal void Validate(bool offline)
    {
        if (Environment is not ("vulkan1.2" or "vulkan1.3" or "universal"))
            throw new ArgumentException("Unsupported shader target environment: " + Environment, nameof(Environment));
        if (Version is not (0x00010300 or 0x00010400 or 0x00010500 or 0x00010600))
            throw new ArgumentOutOfRangeException(nameof(Version), "Managed output supports SPIR-V 1.3 through 1.6.");
        if (Environment == "vulkan1.2" && Version > 0x00010500)
            throw new ArgumentException("Vulkan 1.2 cannot select SPIR-V newer than 1.5.", nameof(Version));
        if (offline && Environment == "universal")
            throw new ArgumentException("The offline LLVM backend requires a Vulkan target environment.", nameof(Environment));
        if (AllowedExtensions?.Any(e => string.IsNullOrWhiteSpace(e) || !e.StartsWith("SPV_", StringComparison.Ordinal) || e.Any(char.IsControl)) == true)
            throw new ArgumentException("SPIR-V extension names must be explicit SPV_ identifiers.", nameof(AllowedExtensions));
    }
}
