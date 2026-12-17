using Sia.Shader.Compiler;
using Sia.Shader.Compiler.Legalization;
using Sia.Shader.Compiler.Model;
using Sia.Shader.Compiler.Translation.Legalization;

namespace Sia.Spirv.Compiler.Compilation;

internal static class OfflineShaderCompiler
{
    public static IReadOnlyList<SpirvArtifact> Compile(
        SpirvFileCompilationRequest request,
        string? targetName,
        Func<SpirvFileCompilationRequest, IOfflineShaderBackend> openBackend)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Target);
        var target = request.Target;
        target.Validate(offline: true, wgsl: request.EmitWgsl);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.AssemblyPath, "assemblyPath");
        ArgumentException.ThrowIfNullOrWhiteSpace(request.OutputDirectory, "outputDirectory");

        var frontend = new CilFrontend().Analyze(request.AssemblyPath);
        frontend.ThrowIfFailed();
        if (frontend.Kernels.Count == 0) {
            return [];
        }
        foreach (var kernel in frontend.Kernels) {
            ShaderTargetValidator.ValidateStage(target, kernel.Stage);
        }

        var backend = openBackend(request);
        Directory.CreateDirectory(request.OutputDirectory);

        var store = new ShaderArtifactStore(request, targetName);
        var artifacts = new List<SpirvArtifact>(frontend.Kernels.Count);
        foreach (var kernel in frontend.Kernels) {
            artifacts.Add(CompileKernel(request, kernel, backend, store));
        }
        return artifacts;
    }

    private static SpirvArtifact CompileKernel(
        SpirvFileCompilationRequest request,
        ShaderKernel sourceKernel,
        IOfflineShaderBackend backend,
        ShaderArtifactStore store)
    {
        var target = request.Target;
        var (plan, layout) = new ShaderLegalizationPlanner().ResolveWithLayout(sourceKernel, target.ResourceLimits, target.KernelAbi);
        var paths = store.GetPaths(plan.Kernel);

        if (!request.EmitWgsl) {
            File.Delete(paths.Wgsl);
        }
        var sourceHash = store.ComputeSourceHash(plan, backend.Versions);
        if (store.ReadCached(plan.Kernel, paths, sourceHash) is { } artifact) {
            return artifact;
        }
        if (request.EmitWgsl) {
            File.Delete(paths.Wgsl);
        }

        backend.Compile(request, plan.Kernel, layout, paths);
        return store.Publish(plan, layout, paths, backend.Versions, sourceHash);
    }

}
