using System.Buffers;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using Sia.Shader.Compiler.Spirv;

namespace Sia.Shader.Compiler;

public sealed record ShaderTarget
{
    public static ShaderTarget Default { get; } = new();
    public SpirvTarget Spirv { get; init; } = SpirvTarget.Default;
    public KernelAbi KernelAbi { get; init; } = KernelAbi.WebGpu;
    public ShaderResourceLimits ResourceLimits { get; init; } = ShaderResourceLimits.Default;
    public ImmutableHashSet<string>? AllowedWgslEnables { get; init; }
    public ImmutableHashSet<ShaderStage>? AllowedStages { get; init; }

    internal void Validate(bool offline = false, bool wgsl = false)
    {
        ArgumentNullException.ThrowIfNull(ResourceLimits);
        ResourceLimits.Validate();
        if (!Enum.IsDefined(KernelAbi)) throw new ArgumentOutOfRangeException(nameof(KernelAbi));
        ArgumentNullException.ThrowIfNull(Spirv);
        Spirv.Validate(offline);
        if (wgsl && KernelAbi != KernelAbi.WebGpu)
            throw new ArgumentException("WGSL output requires the WebGPU kernel ABI.", nameof(KernelAbi));
        if (AllowedStages?.Any(stage => !Enum.IsDefined(stage)) == true)
            throw new ArgumentOutOfRangeException(nameof(AllowedStages));
        if (AllowedWgslEnables?.Any(e => string.IsNullOrWhiteSpace(e) || e.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_')) == true)
            throw new ArgumentException("WGSL enables must be explicit identifiers.", nameof(AllowedWgslEnables));
    }

    public string Identity {
        get {
            Validate();
            var bytes = new ArrayBufferWriter<byte>();
            using (var json = new Utf8JsonWriter(bytes)) {
                json.WriteStartObject(); json.WriteNumber("schema", 1); json.WriteString("environment", Spirv.Environment);
                json.WriteNumber("version", Spirv.Version); json.WriteNumber("abi", (int)KernelAbi);
                var limits = ResourceLimits;
                json.WriteBoolean("storage", limits.SupportsStorageBuffers); json.WriteBoolean("preferUniform", limits.PreferUniformForBoundedReadOnlyBuffers);
                json.WriteNumber("storageBindings", limits.MaxStorageBuffersPerShaderStage); json.WriteNumber("vertexStorageBindings", limits.MaxStorageBuffersInVertexStage);
                json.WriteNumber("fragmentStorageBindings", limits.MaxStorageBuffersInFragmentStage); json.WriteNumber("storageSize", limits.MaxStorageBufferBindingSize);
                json.WriteNumber("uniformBindings", limits.MaxUniformBuffersPerShaderStage); json.WriteNumber("uniformSize", limits.MaxUniformBufferBindingSize);
                void Set<T>(string name, IEnumerable<T>? values, Action<T> write)
                {
                    if (values is null) { json.WriteNull(name); return; }
                    json.WriteStartArray(name); foreach (var value in values) write(value); json.WriteEndArray();
                }
                Set("capabilities", Spirv.AllowedCapabilities?.Order(), value => json.WriteNumberValue(value));
                Set("extensions", Spirv.AllowedExtensions?.Order(StringComparer.Ordinal), value => json.WriteStringValue(value));
                Set("wgslEnables", AllowedWgslEnables?.Order(StringComparer.Ordinal), value => json.WriteStringValue(value));
                Set("stages", AllowedStages?.Order(), value => json.WriteNumberValue((int)value));
                json.WriteEndObject();
            }
            return Convert.ToHexString(SHA256.HashData(bytes.WrittenSpan));
        }
    }
}
