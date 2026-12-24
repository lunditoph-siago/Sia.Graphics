namespace Sia.Vulkan.Generators;

internal sealed record Member(string Type, string Name, int Count)
{
    internal string FieldName {
        get {
            var name = Name;
            foreach (var prefix in new[] { "pfn", "pp", "p" }) {
                if (name.StartsWith(prefix, StringComparison.Ordinal) &&
                    name.Length > prefix.Length && char.IsUpper(name[prefix.Length]))
                    return name.Substring(prefix.Length);
            }
            return char.ToUpperInvariant(name[0]) + name.Substring(1);
        }
    }
}

internal sealed record Record(bool Union, Member[] Members);
internal sealed record Function(string Section, string Name, string Result, Member[] Parameters);

internal sealed class HeaderSet
{
    internal Dictionary<string, string> Handles { get; } = [];
    internal Dictionary<string, Record> Records { get; } = [];
    internal Dictionary<string, List<string>> Enums { get; } = [];
    internal Dictionary<string, string> Flags { get; } = [];
    internal Dictionary<string, Function> Functions { get; } = [];
    internal Dictionary<string, Function> Callbacks { get; } = [];
    internal Dictionary<string, string> Aliases { get; } = new() {
        ["void"] = "void", ["char"] = "byte", ["uint8_t"] = "byte", ["uint16_t"] = "ushort",
        ["int32_t"] = "int", ["uint32_t"] = "uint", ["uint64_t"] = "ulong", ["float"] = "float",
        ["size_t"] = "nuint", ["HWND"] = "nint", ["HINSTANCE"] = "nint", ["PFN_vkVoidFunction"] = "nint",
        ["Window"] = "nuint", ["VisualID"] = "nuint"
    };

    internal string ManagedType(string type)
    {
        if (type is "Display*" or "wl_display*" or "wl_surface*") return "nint";
        var name = type.TrimEnd('*');
        var pointers = type.Substring(name.Length);
        if (Aliases.TryGetValue(name, out var primitive)) return primitive + pointers;
        if (Callbacks.TryGetValue(name, out var callback)) return Pointer(callback) + pointers;
        if (Handles.ContainsKey(name) || Records.ContainsKey(name) || Enums.ContainsKey(name) || Flags.ContainsKey(name))
            return type;
        throw new InvalidDataException($"Unsupported Vulkan type {type}.");
    }

    internal string Pointer(Function f)
    {
        var types = f.Parameters.Select(p => ManagedType(p.Type)).Append(ManagedType(f.Result));
        return $"delegate* unmanaged<{string.Join(", ", types)}>";
    }
}
