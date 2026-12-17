using Sia.Shader.Compiler.Legalization;
using Sia.Shader.Compiler.Model;
using Sia.Spirv.Runtime;

namespace Sia.Spirv.Compiler.Compilation;

public interface IOfflineShaderBackend
{
    string CacheKey { get; }
    SpirvToolchainInfo Versions { get; }

    void Compile(
        SpirvFileCompilationRequest request,
        ShaderKernel kernel,
        KernelAbiLayout layout,
        ShaderArtifactPaths paths);
}

public readonly record struct ShaderArtifactPaths(string Spirv, string? Wgsl, string? LlvmIr)
{
    internal string Manifest => Spirv + ".json";
    internal string Llvm => LlvmIr ?? Path.ChangeExtension(Spirv, ".ll");
    internal string RawLlvm => Path.ChangeExtension(Spirv, ".raw.ll");
}
