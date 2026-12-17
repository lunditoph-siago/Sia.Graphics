using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Sia.Shader;
using Sia.Shader.Compiler;
using Sia.Shader.Compiler.Legalization;
using Sia.Shader.Compiler.Metadata;
using Sia.Shader.Compiler.Model;

namespace Sia.Spirv.Compiler.Compilation;

internal sealed class ShaderArtifactStore(SpirvFileCompilationRequest request, string? targetName)
{
    internal static string CompilerSha256 { get; } = ComputeFileSha256(typeof(ShaderCompiler).Assembly.Location);
    private static readonly string s_CompilerIdentity = string.Join('|',
        ComputeFileSha256(typeof(SpirvCompiler).Assembly.Location),
        CompilerSha256,
        ComputeFileSha256(typeof(Gpu).Assembly.Location));

    private readonly string _targetIdentity = request.Target.Identity;
    private readonly string _inputIdentity = InputIdentity(request.AssemblyPath);

    private static string InputIdentity(string assemblyPath)
    {
        var intrinsics = IntrinsicCatalog.GetAssemblyPath(assemblyPath);
        return string.Join('|', ComputeFileSha256(assemblyPath),
            File.Exists(intrinsics) ? ComputeFileSha256(intrinsics) : null);
    }

    public string ComputeSourceHash(ShaderLegalizationPlan plan, SpirvManifestToolchain versions)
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
        var binary = targetName is null ? paths.Spirv : GetCachedBinaryPath(paths.Manifest, paths.Spirv);
        return IsCacheHit(paths.Manifest, binary, paths.Wgsl, paths.Llvm, sourceHash, request.EmitWgsl, request.EmitLlvmIr)
            ? CreateArtifact(kernel, paths, binary, cacheHit: true)
            : null;
    }

    public SpirvArtifact Publish(
        ShaderLegalizationPlan plan,
        KernelAbiLayout layout,
        ShaderArtifactPaths paths,
        SpirvManifestToolchain versions,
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
            Path.GetRelativePath(request.OutputDirectory, binary).Replace('\\', '/'),
            sha256);
        manifest = manifest with { CompilationTargetSha256 = _targetIdentity };
        File.WriteAllText(paths.Manifest,
            JsonSerializer.Serialize(manifest, ShaderManifestBuilder.JsonOptions) + Environment.NewLine,
            new UTF8Encoding(false));
        return CreateArtifact(plan.Kernel, paths, binary, cacheHit: false);
    }

    private SpirvArtifact CreateArtifact(ShaderKernel kernel, ShaderArtifactPaths paths, string binary, bool cacheHit)
        => new(kernel, binary, request.EmitWgsl ? paths.Wgsl : null, paths.Manifest,
            request.EmitLlvmIr ? paths.Llvm : null, cacheHit);

    private static bool IsCacheHit(
        string manifestPath,
        string spirvPath,
        string wgslPath,
        string llvmPath,
        string sourceHash,
        bool emitWgsl,
        bool emitLlvmIr)
    {
        if (!File.Exists(manifestPath) || !File.Exists(spirvPath) ||
            emitWgsl && !File.Exists(wgslPath) ||
            emitLlvmIr && !File.Exists(llvmPath)) {
            return false;
        }
        try {
            using var document = JsonDocument.Parse(File.ReadAllText(manifestPath));
            var root = document.RootElement;
            return root.GetProperty("sourceHash").GetString() == sourceHash &&
                (!root.TryGetProperty("spirvSha256", out var hash) ||
                    hash.ValueKind == JsonValueKind.String && hash.GetString() == ComputeFileSha256(spirvPath));
        }
        catch (JsonException) {
            return false;
        }
    }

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
        var directory = Path.Combine(outputDirectory, "objects");
        Directory.CreateDirectory(directory);
        var destination = Path.Combine(directory, $"{sha256}.spv");
        if (File.Exists(destination) && ComputeFileSha256(destination) == sha256) {
            File.Delete(path);
        }
        else {
            File.Move(path, destination, true);
        }
        return destination;
    }

    private static string GetCachedBinaryPath(string manifestPath, string fallbackPath)
    {
        if (!File.Exists(manifestPath)) {
            return fallbackPath;
        }
        try {
            using var document = JsonDocument.Parse(File.ReadAllText(manifestPath));
            if (document.RootElement.TryGetProperty("spirvSha256", out var value) &&
                value.ValueKind == JsonValueKind.String &&
                value.GetString() is { Length: 64 } hash && hash.All(char.IsAsciiHexDigit)) {
                return Path.Combine(Path.GetDirectoryName(manifestPath)!, "objects", $"{hash}.spv");
            }
        }
        catch (JsonException) {
        }
        return fallbackPath;
    }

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
