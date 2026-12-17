using Sia.Shader.Compiler;

namespace Sia.Spirv.Compiler.Compilation;

public sealed class SpirvCompiler
{
    private readonly IOfflineShaderBackend? _backend;

    public SpirvCompiler() { }

    public SpirvCompiler(IOfflineShaderBackend backend)
    {
        ArgumentNullException.ThrowIfNull(backend);
        ArgumentException.ThrowIfNullOrWhiteSpace(backend.CacheKey, nameof(backend));
        _backend = backend;
    }

    public IReadOnlyList<SpirvArtifact> CompileAssembly(SpirvFileCompilationRequest request)
    {
        var artifacts = OfflineShaderCompiler.Compile(request, null, _backend);
        ShaderArtifactStore.WriteArtifactList(request.OutputDirectory, artifacts);
        return artifacts;
    }

    public IReadOnlyList<SpirvArtifact> CompileVariants(
        SpirvFileCompilationRequest request,
        IReadOnlyDictionary<string, ShaderResourceLimits> targets)
    {
        OfflineShaderCompiler.ValidateTarget(request, _backend);
        SpirvVariantConfiguration.ValidateTargets(targets);
        var artifacts = new List<SpirvArtifact>();
        foreach (var (name, profile) in targets.OrderBy(static target => target.Key, StringComparer.Ordinal)) {
            artifacts.AddRange(OfflineShaderCompiler.Compile(
                request with { Target = request.Target with { ResourceLimits = profile } }, name, _backend));
        }
        ShaderArtifactStore.WriteArtifactList(request.OutputDirectory, artifacts);
        return artifacts;
    }
}
