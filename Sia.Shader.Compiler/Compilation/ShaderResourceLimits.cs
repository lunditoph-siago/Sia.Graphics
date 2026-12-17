using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sia.Shader.Compiler;

public sealed record ShaderResourceLimits
{
    public static ShaderResourceLimits Default { get; } = new();

    public bool SupportsStorageBuffers { get; init; } = true;

    public bool PreferUniformForBoundedReadOnlyBuffers { get; init; }

    public int MaxStorageBuffersPerShaderStage { get; init; } = int.MaxValue;

    public int MaxStorageBuffersInVertexStage { get; init; } = int.MaxValue;

    public int MaxStorageBuffersInFragmentStage { get; init; } = int.MaxValue;

    public ulong MaxStorageBufferBindingSize { get; init; } = ulong.MaxValue;

    public int MaxUniformBuffersPerShaderStage { get; init; } = int.MaxValue;

    public ulong MaxUniformBufferBindingSize { get; init; } = ulong.MaxValue;

    public static ShaderResourceLimits Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        try {
            var profile = JsonSerializer.Deserialize<ShaderResourceLimits>(File.ReadAllText(path),
                new JsonSerializerOptions {
                    PropertyNameCaseInsensitive = true,
                    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
                }) ?? throw new InvalidDataException("The shader target profile must contain an object.");
            profile.Validate();
            return profile;
        }
        catch (JsonException exception) {
            throw new InvalidDataException($"The shader target profile '{path}' is not valid JSON.", exception);
        }
    }

    internal void Validate()
    {
        if (MaxStorageBuffersPerShaderStage < 0 || MaxStorageBuffersInVertexStage < 0 ||
            MaxStorageBuffersInFragmentStage < 0 || MaxUniformBuffersPerShaderStage < 0) {
            throw new InvalidDataException("Shader target buffer limits must be non-negative.");
        }
    }

    public int GetStorageBufferLimit(ShaderStage stage)
    {
        var stageLimit = stage switch {
            ShaderStage.Vertex => MaxStorageBuffersInVertexStage,
            ShaderStage.Fragment => MaxStorageBuffersInFragmentStage,
            ShaderStage.Compute => MaxStorageBuffersPerShaderStage,
            _ => throw new ArgumentOutOfRangeException(nameof(stage))
        };
        return SupportsStorageBuffers ? Math.Min(MaxStorageBuffersPerShaderStage, stageLimit) : 0;
    }
}
