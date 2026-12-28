using ClangSharp.Interop;
using static ClangSharp.Interop.CXCursorKind;
using static ClangSharp.Interop.CXTypeKind;

namespace Sia.D3D12.Generators;

internal sealed class HeaderReader(Selection selection, CXCursor root)
{
    private readonly HashSet<string> _types = [.. selection.Enums, .. selection.Records,
        .. selection.Groups().SelectMany(group => group.Interfaces.Keys)];

    private readonly ILookup<(CXCursorKind, string), CXCursor> _declarations = root.Children()
        .Where(cursor => cursor.Kind is CXCursor_FunctionDecl or CXCursor_VarDecl ||
            cursor.Kind is CXCursor_EnumDecl or CXCursor_StructDecl && cursor.IsDefinition)
        .ToLookup(cursor => (cursor.Kind, cursor.GetSpelling()));

    internal HeaderSet Read()
    {
        var sdk = Find(CXCursor_EnumDecl, "SiaSdk").Children().Single().EnumConstantDeclValue;
        var groups = selection.Groups().ToDictionary(group => group.File, group =>
            group.Interfaces.Select(pair => ReadInterface(pair.Key, pair.Value)).ToArray());
        var records = new List<NativeRecord>();
        foreach (var name in selection.Records)
            records.Add(ReadRecord(Find(CXCursor_StructDecl, name), name, records));
        return new(checked((uint)sdk), selection.Enums.Select(ReadEnum).ToArray(),
            records.ToArray(), selection.Exports.Select(ReadExport).ToArray(), groups);
    }

    private CXCursor Find(CXCursorKind kind, string symbol)
    {
        var matches = _declarations[(kind, symbol)];
        if (matches.Count() != 1)
            throw new InvalidDataException($"Expected one declaration of '{symbol}', found {matches.Count()}.");
        return matches.Single();
    }

    private NativeEnum ReadEnum(string name)
    {
        var type = Find(CXCursor_EnumDecl, name);
        if (type.Type.SizeOf != 4) throw new InvalidDataException($"Unsupported size of enum '{name}'.");
        return new(name, type.Children().Where(child => child.Kind == CXCursor_EnumConstantDecl)
            .ToDictionary(item => item.GetSpelling(), item => unchecked((int)item.EnumConstantDeclValue)));
    }

    private NativeRecord ReadRecord(CXCursor type, string name, List<NativeRecord> records)
    {
        var fields = new List<Field>();
        Field[] union = [];
        long size = 0, alignment = 1;
        foreach (var field in type.Children().Where(child => child.Kind is CXCursor_FieldDecl or CXCursor_UnionDecl)) {
            var boundary = field.Type.AlignOf;
            size = Align(size, boundary);
            if (field.Kind == CXCursor_UnionDecl && field.IsAnonymous) {
                if (union.Length != 0) throw new InvalidDataException($"Multiple unions in '{name}'.");
                // Preserve declaration order, including fields after D3D12_ROOT_PARAMETER's union.
                fields.Add(new("Data", "Union", 0));
                union = field.Children().Where(child => child.Kind == CXCursor_FieldDecl).Select(UnionField).ToArray();
            }
            else {
                if (field.OffsetOfField != size * 8) throw new InvalidDataException($"Unsupported layout of '{name}'.");
                fields.Add(ReadField(field));
            }
            alignment = Math.Max(alignment, boundary);
            size += field.Type.SizeOf;
        }
        if (type.Type.SizeOf != Align(size, alignment) || type.Type.AlignOf != alignment)
            throw new InvalidDataException($"Unsupported layout of '{name}'.");
        return new(name, fields.ToArray(), union);

        Field UnionField(CXCursor field)
        {
            // D3D12_INDIRECT_ARGUMENT_DESC embeds unnamed structs in its union.
            var nested = field.Type.Declaration;
            if (nested.Kind != CXCursor_StructDecl || !nested.IsAnonymous) return ReadField(field);
            var member = field.GetSpelling();
            var nestedName = name + "_" + member;
            records.Add(ReadRecord(nested, nestedName, records));
            return new(member, nestedName, 0);
        }

        static long Align(long offset, long boundary) => (offset + boundary - 1) & -boundary;
    }

    private Field ReadField(CXCursor cursor)
    {
        var name = cursor.GetSpelling();
        if (cursor.IsBitField || name.Length == 0) throw new InvalidDataException($"Unsupported field '{name}'.");
        var type = cursor.Type;
        var count = type.kind == CXType_ConstantArray ? type.ArraySize : 0;
        if (count != 0) type = type.ArrayElementType;
        var managed = Translate(type);
        var width = managed switch {
            "byte" => 1,
            "ushort" => 2,
            "ulong" => 8,
            "uint" or "int" or "float" or "nuint" => 4,
            _ when managed.EndsWith("*", StringComparison.Ordinal) || selection.Enums.Contains(managed) => 4,
            _ when selection.Records.Contains(managed) => type.SizeOf,
            _ => throw new InvalidDataException($"Unsupported field '{name}'.")
        };
        if (type.SizeOf != width) throw new InvalidDataException($"Unexpected size of '{name}'.");
        return new(name, managed, count);
    }

    private Export ReadExport(string name)
    {
        var cursor = Find(CXCursor_FunctionDecl, name);
        var library = name.IndexOf("DXGI", StringComparison.Ordinal) >= 0 ? "dxgi" : "d3d12";
        return new(library, ReadFunction(cursor, cursor.Type));
    }

    private ComType ReadInterface(string name, string[] requested)
    {
        var table = Find(CXCursor_StructDecl, name + "Vtbl");
        var needed = new HashSet<string>(["QueryInterface", "AddRef", "Release", .. requested]);
        if (needed.Count != requested.Length + 3) throw new InvalidDataException($"Repeated method on '{name}'.");
        var methods = new List<Function>();
        foreach (var field in table.Children().Where(child => child.Kind == CXCursor_FieldDecl)) {
            if (!needed.Remove(field.GetSpelling())) continue;
            var bits = field.Type.SizeOf * 8;
            if (field.Type.kind != CXType_Pointer || bits <= 0 || field.OffsetOfField < 0 || field.OffsetOfField % bits != 0)
                throw new InvalidDataException($"Invalid vtable entry '{name}.{field.GetSpelling()}'.");
            var slot = checked((int)(field.OffsetOfField / bits));
            methods.Add(ReadFunction(field, field.Type.PointeeType, name, slot));
        }
        if (needed.Count != 0)
            throw new InvalidDataException($"Missing '{name}' methods: {string.Join(", ", needed)}.");
        return new(name, ReadIid(name), methods.ToArray());
    }

    private Guid ReadIid(string name)
    {
        // The Windows C header declares IID_IUnknown as extern. Its value lives in UUID.LIB.
        if (name == "IUnknown") return new Guid("00000000-0000-0000-c000-000000000046");
        var variable = Find(CXCursor_VarDecl, "Sia_IID_" + name);
        var fields = variable.Children().Single(child => child.Kind == CXCursor_InitListExpr)
            .Children().Select(static child => {
                using var value = child.Evaluate;
                if (value.Handle == IntPtr.Zero || value.Kind != CXEvalResultKind.CXEval_Int)
                    throw new InvalidDataException("Invalid IID component.");
                return value.AsUnsigned;
            }).ToArray();
        if (fields.Length != 11) throw new InvalidDataException($"Invalid IID for '{name}'.");
        checked {
            return new Guid((uint)fields[0], (ushort)fields[1], (ushort)fields[2],
                (byte)fields[3], (byte)fields[4], (byte)fields[5], (byte)fields[6],
                (byte)fields[7], (byte)fields[8], (byte)fields[9], (byte)fields[10]);
        }
    }

    private Function ReadFunction(CXCursor cursor, CXType signature, string? receiver = null, int slot = -1)
    {
        var name = cursor.GetSpelling();
        var parameters = cursor.Children().Where(child => child.Kind == CXCursor_ParmDecl)
            .Select(ReadParameter).ToArray();
        if (signature.kind != CXType_FunctionProto || signature.IsFunctionTypeVariadic ||
            signature.FunctionTypeCallingConv != CXCallingConv.CXCallingConv_X86StdCall ||
            signature.NumArgTypes != parameters.Length)
            throw new InvalidDataException($"Unsupported signature for '{name}'.");
        if (receiver != null) {
            if (parameters.Length == 0 || parameters[0] != new Parameter("This", receiver + "*"))
                throw new InvalidDataException($"Invalid receiver for '{receiver}.{name}'.");
            parameters = parameters.Skip(1).ToArray();
        }
        return new(name, Translate(signature.ResultType), parameters, slot);
    }

    private Parameter ReadParameter(CXCursor cursor)
    {
        var name = cursor.GetSpelling();
        if (name.Length == 0) throw new InvalidDataException("Unnamed D3D12 parameter or field.");
        var type = cursor.Type;
        return new(name, type.kind == CXType_ConstantArray ? Translate(type.ArrayElementType) + "*" : Translate(type));
    }

    private string Translate(CXType type)
    {
        if (type.kind == CXType_Pointer) return Translate(type.PointeeType) + "*";
        if (type.kind == CXType_Void) return "void";
        var name = type.Declaration.GetSpelling();
        return name switch {
            "HRESULT" or "INT" or "BOOL" or "LONG" => "int",
            "UINT" or "ULONG" or "DXGI_USAGE" => "uint",
            "UINT8" or "BYTE" => "byte",
            "UINT16" => "ushort",
            "FLOAT" => "float",
            "SIZE_T" => "nuint",
            "LPCSTR" => "byte*",
            "LPVOID" => "void*",
            "ID3DBlob" => "ID3D10Blob",
            "D3D12_PRIMITIVE_TOPOLOGY" => "D3D_PRIMITIVE_TOPOLOGY",
            "UINT64" or "D3D12_GPU_VIRTUAL_ADDRESS" => "ulong",
            "REFIID" => "Guid*",
            "HANDLE" or "HWND" => "nint",
            _ when _types.Contains(name) => name,
            _ => throw new InvalidDataException($"Unsupported native type '{type.GetSpelling()}'.")
        };
    }
}
