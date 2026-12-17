using Sia.Shader.Compiler.Model;

namespace Sia.Spirv.Compiler.Compilation;

public sealed record SpirvArtifact(
    ShaderKernel Kernel,
    string SpirvPath,
    string? WgslPath,
    string ManifestPath,
    string? LlvmIrPath,
    bool CacheHit);
