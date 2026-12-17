using Sia.Shader.Compiler;
using Sia.Spirv.Compiler.LLVM;

namespace Sia.Spirv.Compiler.Compilation;

public sealed class SpirvCompiler
{
    public IReadOnlyList<SpirvArtifact> CompileAssembly(SpirvFileCompilationRequest request)
    {
        var artifacts = OfflineShaderCompiler.Compile(request, null, LlvmShaderBackend.Open);
        ShaderArtifactStore.WriteArtifactList(request.OutputDirectory, artifacts);
        return artifacts;
    }

    public IReadOnlyList<SpirvArtifact> CompileVariants(
        SpirvFileCompilationRequest request,
        IReadOnlyDictionary<string, ShaderResourceLimits> targets)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Target);
        LlvmToolchain.ValidateTarget(request.Target, request.EmitWgsl);
        SpirvVariantConfiguration.ValidateTargets(targets);
        var artifacts = new List<SpirvArtifact>();
        foreach (var (name, profile) in targets.OrderBy(static target => target.Key, StringComparer.Ordinal)) {
            artifacts.AddRange(OfflineShaderCompiler.Compile(
                request with { Target = request.Target with { ResourceLimits = profile } }, name, LlvmShaderBackend.Open));
        }
        ShaderArtifactStore.WriteArtifactList(request.OutputDirectory, artifacts);
        return artifacts;
    }
}
