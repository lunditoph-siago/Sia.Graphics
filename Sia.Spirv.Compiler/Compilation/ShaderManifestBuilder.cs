using System.Security.Cryptography;
using System.Text.Json;
using Sia.Shader;
using Sia.Shader.Compiler;
using Sia.Shader.Compiler.Legalization;
using Sia.Shader.Compiler.Model;
using Sia.Spirv.Runtime;

namespace Sia.Spirv.Compiler.Compilation;

internal static class ShaderManifestBuilder
{
    internal static readonly JsonSerializerOptions JsonOptions = new() {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        WriteIndented = true
    };

    public static SpirvArtifactManifest Create(
        SpirvFileCompilationRequest request,
        ShaderLegalizationPlan legalizationPlan,
        KernelAbiLayout layout,
        SpirvToolchainInfo versions,
        string spirvPath,
        string sourceHash,
        string? targetName,
        string spirvFile,
        string spirvSha256)
    {
        var kernel = legalizationPlan.Kernel;
        var resources = new List<SpirvResourceBinding>();
        var pushConstants = new List<SpirvPushConstant>();
        foreach (var (parameter, slot) in layout.GetParameters(kernel)) {
            if (slot.Binding is { } binding && CreateManifestResource(parameter, binding) is { } resource) {
                resources.Add(resource);
            }
            else if (slot.Scalar is { } scalar) {
                pushConstants.Add(new SpirvPushConstant(
                    parameter.Name,
                    ShaderTypeLayout.GetName(parameter.ScalarType),
                    scalar.ByteOffset,
                    ScalarSlot.Size));
            }
        }
        if (layout.PackedParameters is { } packed) {
            resources.Add(new SpirvResourceBinding(
                PackedParameters.Name,
                "uniform-buffer",
                "read-only",
                "uint32x4",
                KernelAbiLayout.DescriptorSet,
                packed.Binding,
                ScalarSlot.VectorSize,
                (int)packed.ByteSize,
                ScalarSlot.VectorSize,
                ElementCount: packed.VectorCount));
        }
        var stageInputs = kernel.Parameters
            .Where(static parameter => parameter.Kind == KernelParameterKind.StageInput)
            .SelectMany(static parameter => parameter.StageIoLayout!.Fields)
            .Select(CreateManifestStageIo)
            .ToArray();
        var stageOutputs = kernel.ReturnLayout?.Fields
            .Select(CreateManifestStageIo)
            .ToArray() ?? [];
        var storage = resources.Where(static resource => resource.Kind == "storage-buffer").ToArray();
        var uniforms = resources.Where(static resource => resource.Kind == "uniform-buffer").ToArray();
        var bufferRequirements = new SpirvBufferRequirements(
            storage.Length,
            uniforms.Length,
            storage.Select(GetBindingSize).DefaultIfEmpty().Max(),
            uniforms.Select(GetBindingSize).DefaultIfEmpty().Max());
        return new SpirvArtifactManifest(
            kernel.Name,
            kernel.QualifiedName,
            kernel.MetadataToken,
            new SpirvWorkgroupSize(
                kernel.WorkgroupSize.X,
                kernel.WorkgroupSize.Y,
                kernel.WorkgroupSize.Z),
            request.Target.Spirv.Environment,
            ReadSpirvVersion(spirvPath),
            resources,
            pushConstants,
            versions,
            sourceHash,
            request.Target.KernelAbi == KernelAbi.WebGpu ? "webgpu" : "vulkan",
            kernel.Stage.ToString().ToLowerInvariant(),
            request.LlvmPasses,
            legalizationPlan.StrategyIds,
            targetName,
            spirvFile,
            spirvSha256,
            LayoutHash(request.Target.KernelAbi, kernel.Stage, resources, pushConstants, stageInputs, stageOutputs),
            bufferRequirements) {
            StageInputs = stageInputs,
            StageOutputs = stageOutputs
        };
    }

    internal static string LayoutHash(
        KernelAbi abi,
        ShaderStage stage,
        IReadOnlyList<SpirvResourceBinding> resources,
        IReadOnlyList<SpirvPushConstant> pushConstants,
        IReadOnlyList<SpirvStageIo> stageInputs,
        IReadOnlyList<SpirvStageIo> stageOutputs)
        => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new {
            KernelAbi = abi,
            Stage = stage,
            Resources = resources,
            PushConstants = pushConstants,
            StageInputs = stageInputs,
            StageOutputs = stageOutputs
        }, JsonOptions)));

    private static SpirvResourceBinding? CreateManifestResource(KernelParameter parameter, int binding)
    {
        var handleKind = parameter.Kind switch {
            KernelParameterKind.SampledTexture2D => "sampled-texture-2d",
            KernelParameterKind.SampledTexture2DArray => "sampled-texture-2d-array",
            KernelParameterKind.Sampler => "sampler",
            _ => null
        };
        if (handleKind is not null) {
            return new(parameter.Name, handleKind, "read-only", "float32", KernelAbiLayout.DescriptorSet, binding, 0, 0, 0);
        }
        if (parameter.Kind is not (KernelParameterKind.UniformBuffer or
            KernelParameterKind.ReadOnlyStorageBuffer or KernelParameterKind.StorageBuffer)) {
            return null;
        }

        var layout = parameter.PhysicalLayout;
        var scalarType = parameter.ScalarType;
        return new(
            parameter.Name,
            parameter.Kind == KernelParameterKind.UniformBuffer ? "uniform-buffer" : "storage-buffer",
            parameter.Kind == KernelParameterKind.StorageBuffer ? "read-write" : "read-only",
            layout?.LogicalType.Name ?? ShaderTypeLayout.GetName(scalarType),
            KernelAbiLayout.DescriptorSet,
            binding,
            layout?.Alignment ?? ShaderTypeLayout.GetAlignment(scalarType),
            layout?.Size ?? ShaderTypeLayout.GetSize(scalarType),
            layout?.ArrayStride ?? ShaderTypeLayout.GetArrayStride(scalarType),
            layout is null ? null : CreateManifestFields(layout),
            parameter.BufferLength);
    }

    private static ulong GetBindingSize(SpirvResourceBinding resource) =>
        checked((ulong)resource.ArrayStride * (ulong)(resource.ElementCount ?? 1));

    private static IReadOnlyList<SpirvStructFieldLayout> CreateManifestFields(
        PhysicalStructLayout layout) =>
        layout.LogicalType.Fields.Select((field, logicalFieldIndex) => {
            var member = layout.GetLogicalMember(logicalFieldIndex);
            return new SpirvStructFieldLayout(
                field.Name,
                ShaderTypeLayout.GetName(field.Type),
                member.Offset,
                member.Alignment,
                member.Size);
        }).ToArray();

    private static SpirvStageIo CreateManifestStageIo(StageIoField field) =>
        new(
            field.Name,
            field.Kind switch {
                StageIoKind.Location => "location",
                StageIoKind.Position => "position",
                StageIoKind.VertexIndex => "vertex-index",
                StageIoKind.InstanceIndex => "instance-index",
                StageIoKind.FragmentPosition => "fragment-position",
                StageIoKind.FrontFacing => "front-facing",
                StageIoKind.FragmentDepth => "fragment-depth",
                _ => throw new ArgumentOutOfRangeException(nameof(field))
            },
            ShaderTypeLayout.GetName(field.Type),
            field.Location,
            field.Flat,
            field.Interpolation?.ToString().ToLowerInvariant(),
            field.Sampling?.ToString().ToLowerInvariant());

    private static string ReadSpirvVersion(string path)
    {
        using var stream = File.OpenRead(path);
        Span<byte> header = stackalloc byte[8];
        stream.ReadExactly(header);
        var magic = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(header);
        if (magic != 0x07230203) {
            throw new InvalidDataException($"'{path}' does not contain a SPIR-V module.");
        }
        var version = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
        return $"{(version >> 16) & 0xff}.{(version >> 8) & 0xff}";
    }

}
