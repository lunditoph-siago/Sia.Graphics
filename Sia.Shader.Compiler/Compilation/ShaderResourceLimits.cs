using System.Text.Json;
using System.Text.Json.Serialization;
using Sia.Shader.Layout;

namespace Sia.Shader.Compiler;

public sealed record ShaderResourceLimits : ShaderLimits
{
    public static ShaderResourceLimits Default { get; } = new();

    public bool PreferUniformForBoundedReadOnlyBuffers { get; init; }

    public ShaderResourceLimits() { }
    public ShaderResourceLimits(ShaderLimits limits) : base(limits ?? throw new ArgumentNullException(nameof(limits))) { }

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
}
