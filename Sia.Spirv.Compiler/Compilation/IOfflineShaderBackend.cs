using Sia.Shader.Compiler.Legalization;
using Sia.Shader.Compiler.Model;
using Sia.Spirv.Runtime;

namespace Sia.Spirv.Compiler.Compilation;

internal interface IOfflineShaderBackend
{
    SpirvToolchainInfo Versions { get; }

    void Compile(
        SpirvFileCompilationRequest request,
        ShaderKernel kernel,
        KernelAbiLayout layout,
        ShaderArtifactPaths paths);
}

internal readonly record struct ShaderArtifactPaths(string Llvm, string RawLlvm, string Spirv, string Wgsl, string Manifest);
