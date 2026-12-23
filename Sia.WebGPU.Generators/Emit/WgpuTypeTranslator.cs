namespace Sia.WebGPU.Generators;

internal sealed class WgpuTypeTranslator(WgpuHeader header)
{
    private readonly Dictionary<string, WgpuCallback> _callbacks =
        header.Callbacks.ToDictionary(static c => c.Name, StringComparer.Ordinal);
    private readonly HashSet<string> _handles =
        new(header.Handles.Select(static h => h.Name), StringComparer.Ordinal);
    private readonly HashSet<string> _types =
        new(header.Structs.Select(static s => s.Name).Concat(header.Enums.Select(static e => e.Name)),
            StringComparer.Ordinal);

    public string Translate(string type)
    {
        var name = type.TrimEnd('*');
        var suffix = type.Substring(name.Length);
        if (_callbacks.TryGetValue(name, out var callback)) {
            var signature = callback.Parameters.Select(p => TranslateData(p.Type))
                .Append(TranslateData(callback.ReturnType));
            return $"delegate* unmanaged[Cdecl]<{string.Join(", ", signature)}>{suffix}";
        }
        return TranslateData(type);
    }

    private string TranslateData(string type)
    {
        var name = type.TrimEnd('*');
        var suffix = type.Substring(name.Length);
        var managed = name switch {
            "void" => "void",
            "int32_t" or "int" => "int",
            "char" or "uint8_t" => "byte",
            "uint16_t" => "ushort",
            "uint32_t" or "WGPUBool" => "uint",
            "uint64_t" or "WGPUFlags" => "ulong",
            "size_t" => "nuint",
            "float" or "double" => name,
            _ when _types.Contains(name) => name,
            _ when _handles.Contains(name) => name + "*",
            _ => throw new InvalidDataException($"Unknown WebGPU type '{type}'."),
        };
        return managed + suffix;
    }
}
