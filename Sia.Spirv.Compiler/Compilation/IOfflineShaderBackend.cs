using Sia.Shader.Compiler.Legalization;
using Sia.Shader.Compiler.Model;

namespace Sia.Spirv.Compiler.Compilation;

internal interface IOfflineShaderBackend
{
    SpirvManifestToolchain Versions { get; }

    void Compile(
        SpirvFileCompilationRequest request,
        ShaderKernel kernel,
        KernelAbiLayout layout,
        ShaderArtifactPaths paths);
}

internal readonly record struct ShaderArtifactPaths(string Llvm, string RawLlvm, string Spirv, string Wgsl, string Manifest);
