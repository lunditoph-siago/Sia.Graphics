using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text.Json;
using Sia.Shader.Layout;

namespace Sia.WebGPU;

public sealed class GpuCapabilityCatalog
{
    public static GpuCapabilityCatalog Standard { get; } = LoadStandard();

    public IReadOnlyDictionary<string, GpuCapabilityDefinition> Definitions { get; }
    public string Fingerprint { get; }

    private GpuCapabilityCatalog(Dictionary<string, GpuCapabilityDefinition> definitions, string fingerprint)
    {
        Definitions = definitions.ToFrozenDictionary(StringComparer.Ordinal);
        Fingerprint = fingerprint;
    }

    public IReadOnlyDictionary<string, CapabilityValue> GetSymbols(IReadOnlyDictionary<string, CapabilityValue> values)
    {
        var symbols = new Dictionary<string, CapabilityValue>(StringComparer.Ordinal);
        foreach (var definition in Definitions.Values) {
            if (definition.ShaderSymbol is { } symbol)
                symbols.Add(symbol, CapabilityValue.Unknown(definition.ValueKind));
        }
        foreach (var (id, value) in values) {
            if (!Definitions.TryGetValue(id, out var definition) || definition.ShaderSymbol is not { } name
                || value.Kind != definition.ValueKind)
                throw new ArgumentException($"Unknown or incompatible capability '{id}'.", nameof(values));
            symbols[name] = value;
        }
        return symbols;
    }

    private static GpuCapabilityCatalog LoadStandard()
    {
        using var stream = typeof(GpuCapabilityCatalog).Assembly.GetManifestResourceStream(
            "Sia.WebGPU.Devices.Capabilities.gpu-capabilities.json")
            ?? throw new InvalidOperationException("The standard GPU capability catalog is missing.");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var bytes = buffer.ToArray();
        using var document = JsonDocument.Parse(bytes);
        var definitions = new Dictionary<string, GpuCapabilityDefinition>(StringComparer.Ordinal);
        var symbols = new HashSet<string>(StringComparer.Ordinal);
        foreach (var element in document.RootElement.GetProperty("definitions").EnumerateArray()) {
            var definition = new GpuCapabilityDefinition(
                element.GetProperty("id").GetString()!,
                Enum.Parse<GpuCapabilityKind>(element.GetProperty("kind").GetString()!),
                Enum.Parse<CapabilityValueKind>(element.GetProperty("valueKind").GetString()!),
                element.GetProperty("shaderSymbol").GetString(),
                element.GetProperty("cMember").GetString(),
                Enum.Parse<GpuLimitComparison>(element.GetProperty("comparison").GetString()!));
            definitions.Add(definition.Id, definition);
            if (definition.ShaderSymbol is { } symbol &&
                (!System.Text.RegularExpressions.Regex.IsMatch(symbol, @"\A[A-Za-z_][A-Za-z0-9_]*\z") || !symbols.Add(symbol))) {
                throw new InvalidOperationException($"Invalid or duplicate shader symbol '{symbol}'.");
            }
        }
        return new GpuCapabilityCatalog(definitions, Convert.ToHexString(SHA256.HashData(bytes)));
    }
}
