using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Sia.Shader;
using Sia.Shader.Compiler;
using Sia.Shader.Compiler.Legalization;
using Sia.Shader.Compiler.Metadata;
using Sia.Shader.Compiler.Model;
using Sia.Spirv.Runtime;

namespace Sia.Spirv.Compiler.Compilation;

internal sealed class ShaderArtifactStore(SpirvFileCompilationRequest request, string? targetName)
{
    internal static string CompilerSha256 { get; } = ComputeFileSha256(typeof(ShaderCompiler).Assembly.Location);
    private static readonly string s_CompilerIdentity = string.Join('|',
        ComputeFileSha256(typeof(SpirvCompiler).Assembly.Location),
        ComputeFileSha256(typeof(SpirvArtifactManifest).Assembly.Location),
        CompilerSha256,
        ComputeFileSha256(typeof(Gpu).Assembly.Location));

    private readonly string _targetIdentity = request.EmitWgsl || request.Target.AllowedWgslEnables is null
        ? request.Target.Identity
        : (request.Target with { AllowedWgslEnables = null }).Identity;
    private readonly string _inputIdentity = InputIdentity(request.AssemblyPath);

    private static string InputIdentity(string assemblyPath)
    {
        var intrinsics = IntrinsicCatalog.GetAssemblyPath(assemblyPath);
        return string.Join('|', ComputeFileSha256(assemblyPath),
            File.Exists(intrinsics) ? ComputeFileSha256(intrinsics) : null);
    }

    public string ComputeSourceHash(ShaderLegalizationPlan plan, SpirvToolchainInfo versions)
    {
        var input = string.Join('|',
            s_CompilerIdentity,
            _inputIdentity,
            _targetIdentity,
            plan.Kernel.MetadataToken,
            plan.Kernel.Stage,
            request.EmitWgsl,
            request.OptimizationLevel,
            request.LlvmPasses,
            request.EmitLlvmIr,
            string.Join(',', plan.StrategyIds),
            versions.Llvm,
            versions.SpirvTools,
            versions.Translator,
            versions.TranslatorSha256);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input)));
    }

    public ShaderArtifactPaths GetPaths(ShaderKernel kernel)
    {
        var fileName = SanitizeFileName(kernel.QualifiedName);
        if (targetName is not null) {
            fileName = $"{targetName}--{fileName}";
        }
        var directory = request.OutputDirectory;
        return new(
            Path.Combine(directory, $"{fileName}.ll"),
            Path.Combine(directory, $"{fileName}.raw.ll"),
            Path.Combine(directory, $"{fileName}.spv"),
            Path.Combine(directory, $"{fileName}.wgsl"),
            Path.Combine(directory, $"{fileName}.spv.json"));
    }

    public SpirvArtifact? ReadCached(ShaderKernel kernel, ShaderArtifactPaths paths, string sourceHash)
    {
        if (!File.Exists(paths.Manifest)) {
            return null;
        }
        SpirvArtifactManifest? manifest;
        try {
            using var stream = File.OpenRead(paths.Manifest);
            manifest = JsonSerializer.Deserialize<SpirvArtifactManifest>(stream, ShaderManifestBuilder.JsonOptions);
        }
        catch (JsonException) {
            return null;
        }
        if (manifest is null || manifest.SourceHash != sourceHash || manifest.TargetName != targetName ||
            manifest.CompilationTargetSha256 != _targetIdentity || manifest.EntryPoint != kernel.Name ||
            manifest.SourceMethod != kernel.QualifiedName || manifest.MetadataToken != kernel.MetadataToken ||
            manifest.ShaderStage != kernel.Stage.ToString().ToLowerInvariant() ||
            manifest.KernelAbi != (request.Target.KernelAbi == KernelAbi.WebGpu ? "webgpu" : "vulkan") ||
            manifest.TargetEnvironment != request.Target.Spirv.Environment ||
            manifest.WorkgroupSize != new SpirvWorkgroupSize(kernel.WorkgroupSize.X, kernel.WorkgroupSize.Y, kernel.WorkgroupSize.Z) ||
            manifest.LayoutSha256 != ShaderManifestBuilder.LayoutHash(request.Target.KernelAbi, kernel.Stage,
                manifest.Resources, manifest.PushConstants, manifest.StageInputs, manifest.StageOutputs) ||
            manifest.SpirvSha256 is not { Length: 64 } hash || !hash.All(char.IsAsciiHexDigit)) {
            return null;
        }
        var binary = targetName is null ? paths.Spirv : GetObjectPath(request.OutputDirectory, hash);
        if (manifest.SpirvFile != RelativePath(binary) ||
            request.EmitWgsl && !MatchesHash(paths.Wgsl, manifest.WgslSha256) ||
            request.EmitLlvmIr && !MatchesHash(paths.Llvm, manifest.LlvmIrSha256) ||
            !MatchesHash(binary, hash)) {
            return null;
        }
        return CreateArtifact(kernel, paths, binary, cacheHit: true);
    }

    public SpirvArtifact Publish(
        ShaderLegalizationPlan plan,
        KernelAbiLayout layout,
        ShaderArtifactPaths paths,
        SpirvToolchainInfo versions,
        string sourceHash)
    {
        if (!request.EmitLlvmIr) {
            File.Delete(paths.Llvm);
        }

        var binary = paths.Spirv;
        var sha256 = ComputeFileSha256(binary);
        if (targetName is not null) {
            binary = StoreBinary(binary, request.OutputDirectory, sha256);
        }
        var manifest = ShaderManifestBuilder.Create(
            request,
            plan,
            layout,
            versions,
            binary,
            sourceHash,
            targetName,
            RelativePath(binary),
            sha256);
        manifest = manifest with {
            CompilationTargetSha256 = _targetIdentity,
            WgslSha256 = request.EmitWgsl ? ComputeFileSha256(paths.Wgsl) : null,
            LlvmIrSha256 = request.EmitLlvmIr ? ComputeFileSha256(paths.Llvm) : null
        };
        File.WriteAllText(paths.Manifest,
            JsonSerializer.Serialize(manifest, ShaderManifestBuilder.JsonOptions) + Environment.NewLine,
            new UTF8Encoding(false));
        return CreateArtifact(plan.Kernel, paths, binary, cacheHit: false);
    }

    private SpirvArtifact CreateArtifact(ShaderKernel kernel, ShaderArtifactPaths paths, string binary, bool cacheHit)
        => new(kernel, binary, request.EmitWgsl ? paths.Wgsl : null, paths.Manifest,
            request.EmitLlvmIr ? paths.Llvm : null, cacheHit);

    private string RelativePath(string path) => Path.GetRelativePath(request.OutputDirectory, path).Replace('\\', '/');

    private static bool MatchesHash(string path, string? hash) =>
        hash is { Length: 64 } && File.Exists(path) && ComputeFileSha256(path) == hash;

    public static void WriteArtifactList(string outputDirectory, IReadOnlyList<SpirvArtifact> artifacts)
    {
        Directory.CreateDirectory(outputDirectory);
        var files = artifacts.SelectMany(static artifact => new[] {
            artifact.SpirvPath, artifact.ManifestPath, artifact.WgslPath, artifact.LlvmIrPath
        }).Where(static path => path is not null)
            .Select(path => Path.GetRelativePath(outputDirectory, path!).Replace('\\', '/'))
            .Append("spirv-artifacts.txt")
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        var fileListPath = Path.Combine(outputDirectory, "spirv-artifacts.txt");
        File.WriteAllText(fileListPath + ".tmp", string.Join('\n', files) + "\n");
        File.Move(fileListPath + ".tmp", fileListPath, true);
    }

    private static string StoreBinary(string path, string outputDirectory, string sha256)
    {
        var destination = GetObjectPath(outputDirectory, sha256);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        if (MatchesHash(destination, sha256)) {
            File.Delete(path);
        }
        else {
            File.Move(path, destination, true);
        }
        return destination;
    }

    private static string GetObjectPath(string outputDirectory, string sha256) =>
        Path.Combine(outputDirectory, "objects", $"{sha256}.spv");

    private static string ComputeFileSha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static string SanitizeFileName(string value)
    {
        var invalid = Path.GetInvalidFileNameChars().ToHashSet();
        return new string(value.Select(character => invalid.Contains(character) ? '_' : character).ToArray());
    }
}
