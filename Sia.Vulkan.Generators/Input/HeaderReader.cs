using System.Globalization;

using ClangSharp.Interop;
using static ClangSharp.Interop.CXCursorKind;
using static ClangSharp.Interop.CXTypeKind;

namespace Sia.Vulkan.Generators;

internal static class HeaderReader
{
    internal static HeaderSet Read(string source, CancellationToken token)
        => ClangParser.Parse("vulkan.h", source,
            ["-x", "c", "-std=c11", "-nostdinc", "--target=x86_64-pc-windows-msvc"],
            unit => Read(unit.Cursor.Children(), token),
            flags: CXTranslationUnit_Flags.CXTranslationUnit_DetailedPreprocessingRecord);

    private static HeaderSet Read(IReadOnlyList<CXCursor> declarations, CancellationToken token)
    {
        var data = new HeaderSet();
        var handles = new Dictionary<uint, string>();
        var pointers = new Dictionary<string, CXCursor>();
        foreach (var cursor in declarations) {
            token.ThrowIfCancellationRequested();
            switch (cursor.Kind) {
                case CXCursor_MacroExpansion:
                    // On 64-bit platforms both handle macros expand to pointers. Retain the
                    // macro identity so non-dispatchable handles stay 64-bit on 32-bit hosts.
                    var macro = cursor.GetSpelling();
                    if (macro is "VK_DEFINE_HANDLE" or "VK_DEFINE_NON_DISPATCHABLE_HANDLE")
                        handles.Add(Offset(cursor), macro == "VK_DEFINE_HANDLE" ? "nint" : "ulong");
                    break;
                case CXCursor_TypedefDecl:
                    var name = cursor.GetSpelling();
                    if (name.StartsWith("PFN_vk", StringComparison.Ordinal))
                        pointers.Add(name.Substring(4), cursor);
                    else if (handles.TryGetValue(Offset(cursor), out var storage))
                        data.Handles.Add(name, storage);
                    else if (name.StartsWith("Vk", StringComparison.Ordinal))
                        ReadAlias(cursor.TypedefDeclUnderlyingType, name, data);
                    break;
                case CXCursor_EnumDecl when cursor.IsDefinition:
                    data.Enums.Add(cursor.GetSpelling(), cursor.Children()
                        .Where(c => c.Kind == CXCursor_EnumConstantDecl)
                        .Select(c => c.GetSpelling() + " = " + c.EnumConstantDeclValue.ToString(CultureInfo.InvariantCulture))
                        .ToList());
                    break;
                case CXCursor_VarDecl:
                    ReadFlag(cursor, data);
                    break;
                case CXCursor_StructDecl or CXCursor_UnionDecl when cursor.IsDefinition:
                    var fields = cursor.Children().Where(c => c.Kind == CXCursor_FieldDecl).Select(ReadField);
                    data.Records.Add(cursor.GetSpelling(), new(cursor.Kind == CXCursor_UnionDecl, fields.ToArray()));
                    break;
                case CXCursor_FunctionDecl:
                    var command = cursor.GetSpelling();
                    if (!pointers.TryGetValue(command, out var pointer) ||
                        pointer.TypedefDeclUnderlyingType.PointeeType.CanonicalType != cursor.Type.CanonicalType)
                        throw new InvalidDataException($"Missing or inconsistent PFN for {command}.");
                    pointers.Remove(command);
                    data.Functions.Add(command, ReadFunction(cursor, command, cursor.Type));
                    break;
            }
        }

        foreach (var pair in pointers) {
            var name = pair.Key;
            if (name == "vkVoidFunction") continue;
            if (!name.EndsWith("Function", StringComparison.Ordinal) &&
                !name.EndsWith("Notification", StringComparison.Ordinal) &&
                name != "vkDebugUtilsMessengerCallbackEXT")
                throw new InvalidDataException($"Unmatched PFN_vk prototype: {name}");
            var cursor = pair.Value;
            data.Callbacks.Add("PFN_" + name, ReadFunction(cursor, name, cursor.TypedefDeclUnderlyingType.PointeeType));
        }
        foreach (var required in new[] { "vkGetInstanceProcAddr", "vkGetDeviceProcAddr", "vkCmdDispatch" })
            if (!data.Functions.ContainsKey(required)) throw new InvalidDataException($"Missing {required}.");
        return data;
    }

    private static uint Offset(CXCursor cursor)
    {
        cursor.Location.GetExpansionLocation(out _, out _, out _, out var offset);
        return offset;
    }

    private static void ReadAlias(CXType underlying, string name, HeaderSet data)
    {
        var type = underlying.GetSpelling();
        if (type is "VkFlags" or "VkFlags64")
            data.Flags.Add(name, type == "VkFlags" ? "uint" : "ulong");
        else if (underlying.Declaration.GetSpelling() != name)
            data.Aliases.Add(name, type.StartsWith("Vk", StringComparison.Ordinal) ? type : data.ManagedType(type));
    }

    private static void ReadFlag(CXCursor cursor, HeaderSet data)
    {
        var type = TypeName(cursor.Type);
        if (!data.Flags.TryGetValue(type, out var storage) || storage != "ulong") return;
        using var value = cursor.Evaluate;
        if (value.Handle == IntPtr.Zero || value.Kind != CXEvalResultKind.CXEval_Int)
            throw new InvalidDataException($"Cannot evaluate {cursor.GetSpelling()}.");
        if (!data.Enums.TryGetValue(type, out var members))
            data.Enums.Add(type, members = []);
        members.Add(cursor.GetSpelling() + " = " + value.AsUnsigned.ToString(CultureInfo.InvariantCulture) + "UL");
    }

    private static Member ReadField(CXCursor field)
    {
        if (field.IsBitField || field.IsAnonymous)
            throw new InvalidDataException($"Unsupported field: {field.GetSpelling()}.");
        var type = field.Type;
        return type.kind == CXType_ConstantArray
            ? new(TypeName(type.ArrayElementType), field.GetSpelling(), checked((int)type.ArraySize))
            : new(TypeName(type), field.GetSpelling(), 0);
    }

    private static Function ReadFunction(CXCursor cursor, string name, CXType signature)
    {
        var parameters = cursor.Children().Where(c => c.Kind == CXCursor_ParmDecl)
            .Select(c => new Member(TypeName(c.Type), c.GetSpelling(), 0)).ToArray();
        if (signature.NumArgTypes != parameters.Length || signature.IsFunctionTypeVariadic)
            throw new InvalidDataException($"Unsupported Vulkan function: {name}.");
        cursor.Location.GetPresumedLocation(out var section, out _, out _);
        using (section)
            return new Function(section.CString, name, TypeName(signature.ResultType), parameters);
    }

    private static string TypeName(CXType type) => type.kind switch {
        CXType_Pointer => TypeName(type.PointeeType) + "*",
        CXType_ConstantArray => TypeName(type.ArrayElementType) + "*",
        CXType_Elaborated or CXType_Typedef or CXType_Record or CXType_Enum => type.Declaration.GetSpelling(),
        _ => type.GetSpelling().Replace("const ", "")
    };
}
