using System.Collections.Immutable;
using Sia.Shader.Compiler.Translation;

namespace Sia.Shader.Compiler.Spirv;

public sealed record SpirvTarget
{
    public static SpirvTarget Default { get; } = new();
    public string Environment { get; init; } = "vulkan1.2";
    public uint Version { get; init; } = 0x00010500;
    public ImmutableHashSet<uint>? AllowedCapabilities { get; init; }
    public ImmutableHashSet<string>? AllowedExtensions { get; init; }

    internal void Validate()
    {
        if (Environment is not ("vulkan1.2" or "vulkan1.3" or "universal"))
            throw new ArgumentException("Unsupported shader target environment: " + Environment, nameof(Environment));
        if (Version is not (0x00010300 or 0x00010400 or 0x00010500 or 0x00010600))
            throw new ArgumentOutOfRangeException(nameof(Version), "Managed output supports SPIR-V 1.3 through 1.6.");
        if (Environment == "vulkan1.2" && Version > 0x00010500)
            throw new ArgumentException("Vulkan 1.2 cannot select SPIR-V newer than 1.5.", nameof(Version));
        if (AllowedExtensions?.Any(e => string.IsNullOrWhiteSpace(e) || !e.StartsWith("SPV_", StringComparison.Ordinal) || e.Any(char.IsControl)) == true)
            throw new ArgumentException("SPIR-V extension names must be explicit SPV_ identifiers.", nameof(AllowedExtensions));
    }

    internal void ValidateInvocationFeature(string extension, bool demotion, SourceSpan span)
    {
        if (demotion && AllowedCapabilities is { } capabilities && !capabilities.Any(capability => capability == 5379))
            throw new ShaderException(DiagnosticStage.SpirvWrite, "Target does not allow SPIR-V capability 5379.", span);
        if (Version < 0x10600 && AllowedExtensions is { } extensions
            && !extensions.Any(e => StringComparer.Ordinal.Equals(e, extension)))
            throw new ShaderException(DiagnosticStage.SpirvWrite, "Target does not allow SPIR-V extension " + extension + ".", span);
    }

    internal void ValidateMemoryOrder(uint semantics, SourceSpan span)
    {
        if (Environment is "vulkan1.2" or "vulkan1.3" && (semantics & 16) != 0)
            throw new ShaderException(DiagnosticStage.SpirvWrite,
                "Sequentially consistent memory order is unavailable in Vulkan targets; select universal SPIR-V to retain it.", span);
    }

    internal void ValidateImageVersion(SpirvImageAccess access, SourceSpan span)
    {
        uint required = (access.Flags & 16384) != 0 ? 0x10600u : (access.Flags & 12288) != 0 ? 0x10400u : 0;
        if (Version < required)
            throw new ShaderException(DiagnosticStage.SpirvWrite, "Selected SPIR-V version cannot preserve the native image access operands.", span);
    }
}
