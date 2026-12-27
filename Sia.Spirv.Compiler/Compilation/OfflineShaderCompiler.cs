using Sia.Shader.Compiler;
using Sia.Shader.Compiler.Diagnostics;
using Sia.Shader.Compiler.Legalization;
using Sia.Shader.Compiler.Model;
using Sia.Spirv.Compiler.LLVM;

namespace Sia.Spirv.Compiler.Compilation;

internal static class OfflineShaderCompiler
{
    internal static void ValidateTarget(SpirvFileCompilationRequest request, IOfflineShaderBackend? backend)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Target);
        if (backend is null) LlvmToolchain.ValidateTarget(request.Target);
        else request.Target.ValidateForSpirv();
        if (request.EmitWgsl) request.Target.ValidateForWgsl();
    }

    // Both the LLVM emitter and the offline manifest require one word per
    // value parameter and a flat list of scalar or vector buffer fields.
    internal static void ValidateSignature(ShaderKernel kernel)
    {
        foreach (var parameter in kernel.Parameters) {
            if (parameter.Kind == KernelParameterKind.PushConstant &&
                parameter.ScalarType is not (ShaderScalarType.Int32 or ShaderScalarType.UInt32 or
                    ShaderScalarType.Float32)) {
                var type = parameter.PhysicalLayout?.LogicalType.Name ?? parameter.ScalarType.ToString();
                throw Unsupported($"Offline SPIR-V value parameter '{parameter.Name}' has type '{type}'. " +
                    "Only int, uint and float scalars are supported.");
            }
            if (parameter.PhysicalLayout is not { LogicalType: var element }) continue;
            foreach (var field in element.Fields) {
                if (field.Type == ShaderScalarType.Struct) {
                    throw Unsupported("Offline SPIR-V requires flat buffer elements. " +
                        $"Buffer '{parameter.Name}' contains nested field '{element.Name}.{field.Name}'.");
                }
            }
        }

        ShaderCompilationException Unsupported(string message)
            => new([new(CompilationDiagnosticIds.InvalidKernelSignature,
                CompilationDiagnosticSeverity.Error, message, kernel.QualifiedName)]);
    }

    public static IReadOnlyList<SpirvArtifact> Compile(
        SpirvFileCompilationRequest request,
        string? targetName,
        IOfflineShaderBackend? backend)
    {
        ValidateTarget(request, backend);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.AssemblyPath, "assemblyPath");
        ArgumentException.ThrowIfNullOrWhiteSpace(request.OutputDirectory, "outputDirectory");

        var frontend = new CilFrontend().Analyze(request.AssemblyPath);
        frontend.ThrowIfFailed();
        if (frontend.Kernels.Count == 0) {
            return [];
        }
        foreach (var kernel in frontend.Kernels) {
            request.Target.ValidateStage(kernel.Stage);
            ValidateSignature(kernel);
        }

        backend ??= LlvmShaderBackend.Open(request);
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

        if (paths.Wgsl is null) {
            File.Delete(Path.ChangeExtension(paths.Spirv, ".wgsl"));
        }
        var versions = backend.Versions;
        var sourceHash = store.ComputeSourceHash(plan, backend.CacheKey, versions);
        if (store.ReadCached(plan.Kernel, paths, sourceHash) is { } artifact) {
            return artifact;
        }
        if (paths.Wgsl is { } wgsl) {
            File.Delete(wgsl);
        }

        backend.Compile(request, plan.Kernel, layout, paths);
        return store.Publish(plan, layout, paths, versions, sourceHash);
    }
}
