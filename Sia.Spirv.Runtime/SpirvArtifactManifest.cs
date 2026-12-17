namespace Sia.Spirv.Runtime;

public sealed record SpirvArtifactManifest(
    string EntryPoint,
    string SourceMethod,
    int MetadataToken,
    SpirvWorkgroupSize WorkgroupSize,
    string TargetEnvironment,
    string SpirvVersion,
    IReadOnlyList<SpirvResourceBinding> Resources,
    IReadOnlyList<SpirvPushConstant> PushConstants,
    SpirvToolchainInfo Toolchain,
    string SourceHash,
    string KernelAbi = "vulkan",
    string ShaderStage = "compute",
    string? LlvmPasses = null,
    IReadOnlyList<string>? LegalizationStrategies = null,
    string? TargetName = null,
    string? SpirvFile = null,
    string? SpirvSha256 = null,
    string? LayoutSha256 = null,
    SpirvBufferRequirements? BufferRequirements = null,
    string? CompilationTargetSha256 = null)
{
    public IReadOnlyList<SpirvStageIo> StageInputs { get; init; } = [];
    public IReadOnlyList<SpirvStageIo> StageOutputs { get; init; } = [];
    public string? WgslSha256 { get; init; }
    public string? LlvmIrSha256 { get; init; }
}

public sealed record SpirvStageIo(
    string Name,
    string Semantic,
    string Type,
    uint? Location,
    bool Flat,
    string? Interpolation,
    string? Sampling);
