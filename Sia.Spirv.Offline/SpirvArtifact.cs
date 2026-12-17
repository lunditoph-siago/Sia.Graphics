using Sia.Shader.Compiler.Model;

namespace Sia.Spirv.Offline;

public sealed record SpirvArtifact(
    ShaderKernel Kernel,
    string SpirvPath,
    string? WgslPath,
    string ManifestPath,
    string? LlvmIrPath,
    bool CacheHit);
