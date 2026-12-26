using System.Reflection;
using System.Reflection.Metadata;

namespace Sia.Shader.Compiler.Metadata;

internal static class ValueTypes
{
    internal static bool TryEnum(MetadataReader reader, KernelType type, out string underlying)
    {
        underlying = "";
        if (type.Definition.IsNil) return false;
        var definition = reader.GetTypeDefinition(type.Definition);
        if (MetadataNames.GetTypeName(reader, definition.BaseType) != "System.Enum") return false;
        foreach (var handle in definition.GetFields()) {
            var field = reader.GetFieldDefinition(handle);
            if ((field.Attributes & FieldAttributes.Static) != 0) continue;
            if (underlying.Length != 0 || !reader.StringComparer.Equals(field.Name, "value__"))
                throw new InvalidDataException($"Invalid enum storage for '{type.Name}'.");
            underlying = field.DecodeSignature(new KernelTypeProvider(), null).Name;
        }
        if (underlying.Length == 0) throw new InvalidDataException($"Missing enum storage for '{type.Name}'.");
        return true;
    }

    internal static bool TryStruct(MetadataReader reader, KernelType type, out TypeDefinition definition)
    {
        definition = default;
        if (type.Definition.IsNil) return false;
        definition = reader.GetTypeDefinition(type.Definition);
        return MetadataNames.GetTypeName(reader, definition.BaseType) == "System.ValueType"
            && definition.GetGenericParameters().Count == type.Arguments.Length;
    }

    internal static IEnumerable<(string Name, KernelType Type)> Fields(MetadataReader reader, KernelType type)
    {
        if (!TryStruct(reader, type, out var definition))
            throw new InvalidDataException($"Expected a closed value type from the shader assembly, got '{type.Key}'.");
        if ((definition.Attributes & TypeAttributes.ExplicitLayout) != 0)
            throw new InvalidDataException($"Explicit layout is unsupported for '{type.Key}'.");

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var handle in definition.GetFields()) {
            var field = reader.GetFieldDefinition(handle);
            if ((field.Attributes & FieldAttributes.Static) != 0) continue;
            var name = FieldName(reader.GetString(field.Name));
            var member = field.DecodeSignature(new KernelTypeProvider(), type.Arguments);
            if (member.IsByReference || !names.Add(name))
                throw new InvalidDataException($"Invalid shader field '{type.Key}.{name}'.");
            yield return (name, member);
        }
        if (names.Count == 0) throw new InvalidDataException($"Shader struct '{type.Key}' has no fields.");
    }

    internal static string FieldName(string name) =>
        name.StartsWith('<') && name.EndsWith(">k__BackingField", StringComparison.Ordinal)
            ? name[1..name.LastIndexOf('>')] : name;
}
