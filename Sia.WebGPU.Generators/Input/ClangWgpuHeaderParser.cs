using System.Text;

using ClangSharp.Interop;
using static ClangSharp.Interop.CXCursorKind;
using static ClangSharp.Interop.CXTypeKind;

namespace Sia.WebGPU.Generators;

internal static class ClangWgpuHeaderParser
{
    public static WgpuHeader Parse(string path, string source, CancellationToken token)
    {
        // Keep compiler-host headers out of the C ABI, including when targeting the browser.
        var root = Path.Combine(Path.GetDirectoryName(path)!, "__sia_clang");
        var headers = new Dictionary<string, string> {
            [Path.Combine(root, "stddef.h")] = "typedef __SIZE_TYPE__ size_t;\n#define NULL ((void*)0)\n",
            [Path.Combine(root, "math.h")] = "#define NAN (__builtin_nanf(\"\"))\n",
            [Path.Combine(root, "stdint.h")] = """
                typedef __INT32_TYPE__ int32_t;
                typedef __UINT8_TYPE__ uint8_t;
                typedef __UINT16_TYPE__ uint16_t;
                typedef __UINT32_TYPE__ uint32_t;
                typedef __UINT64_TYPE__ uint64_t;
                #define UINT32_C(value) (value)
                #define UINT32_MAX __UINT32_MAX__
                #define UINT64_MAX __UINT64_MAX__
                #define SIZE_MAX __SIZE_MAX__
                """
        };
        return ClangParser.Parse(path, source, ["-x", "c", "-std=c11", "-nostdinc", "-I" + root],
            unit => Read(unit.Cursor, Encoding.UTF8.GetBytes(source), token), headers,
            flags: CXTranslationUnit_Flags.CXTranslationUnit_DetailedPreprocessingRecord);
    }

    private static WgpuHeader Read(CXCursor root, byte[] source, CancellationToken token)
    {
        var handles = new List<WgpuHandle>();
        var structs = new List<WgpuStruct>();
        var enums = new List<WgpuEnum>();
        var flags = new Dictionary<string, List<WgpuEnumValue>>(StringComparer.Ordinal);
        var callbacks = new List<WgpuCallback>();
        var procs = new Dictionary<string, CXType>(StringComparer.Ordinal);
        var exports = new List<CXCursor>();
        var macros = new StringBuilder();
        var boolType = false;
        var flagsType = false;

        foreach (var cursor in root.Children()) {
            token.ThrowIfCancellationRequested();
            if (!cursor.Location.IsFromMainFile) continue;
            var name = cursor.GetSpelling();
            if (cursor.Kind == CXCursor_FunctionDecl && name.StartsWith("wgpu", StringComparison.Ordinal)) {
                exports.Add(cursor);
                continue;
            }
            if (!name.StartsWith("WGPU", StringComparison.Ordinal)) continue;

            switch (cursor.Kind) {
                case CXCursor_MacroDefinition when name.StartsWith("WGPU_", StringComparison.Ordinal):
                    macros.Append("#define ").AppendLine(ReadMacro(cursor.Extent, source));
                    break;
                case CXCursor_EnumDecl when cursor.IsDefinition:
                    enums.Add(ReadEnum(cursor, name));
                    break;
                case CXCursor_StructDecl when cursor.IsDefinition:
                    structs.Add(ReadStruct(cursor, name));
                    break;
                case CXCursor_TypedefDecl:
                    var type = cursor.TypedefDeclUnderlyingType;
                    if (name == "WGPUBool") boolType = type.GetSpelling() == "uint32_t";
                    else if (name == "WGPUFlags") flagsType = type.GetSpelling() == "uint64_t";
                    else if (type.GetSpelling() == "WGPUFlags") flags.Add(name, []);
                    else if (type.kind == CXType_Pointer) {
                        var pointee = type.PointeeType;
                        if (pointee.Declaration.GetSpelling() == name + "Impl")
                            handles.Add(new(name));
                        else if (pointee.kind != CXType_FunctionProto || pointee.IsFunctionTypeVariadic)
                            throw new InvalidDataException($"Unsupported WebGPU pointer typedef {name}.");
                        else if (name.StartsWith("WGPUProc", StringComparison.Ordinal) && name != "WGPUProc")
                            procs.Add("wgpu" + name.Substring("WGPUProc".Length), pointee);
                        else
                            callbacks.Add(new(name, TypeName(pointee.ResultType), Parameters(cursor)));
                    }
                    break;
                case CXCursor_VarDecl when cursor.Type.IsConstQualified:
                    var flag = TypeName(cursor.Type);
                    if (flags.TryGetValue(flag, out var members))
                        members.Add(ReadFlag(cursor, name, flag));
                    break;
            }
        }

        if (!boolType || !flagsType || exports.Count == 0 || procs.Count != exports.Count)
            throw new InvalidDataException("Incomplete WebGPU header.");

        foreach (var group in flags)
            enums.Add(new(group.Key, "ulong", true, group.Value.ToArray()));

        var definitions = macros.ToString();
        var defaults = WgpuMacroParser.ParseInitializers(definitions);
        var declarations = structs.ToDictionary(static s => s.Name);
        foreach (var initializer in defaults) {
            var fields = declarations[initializer.StructName].Fields;
            if (!fields.Select(f => f.Name).SequenceEqual(initializer.Fields.Select(
                f => WgpuNameTransforms.ToPascalCase(f.Name))))
                throw new InvalidDataException($"Invalid field list in {initializer.MacroName}.");
        }
        return new(enums.ToArray(), handles.ToArray(), structs.ToArray(), callbacks.ToArray(),
            exports.Select(cursor => ReadFunction(cursor, procs)).ToArray(),
            WgpuMacroParser.ParseConstants(definitions), defaults);
    }

    private static string ReadMacro(CXSourceRange range, byte[] source)
    {
        // Field names for default initializers are stored in macro comments.
        // Read only active definitions, using Clang's UTF-8 byte ranges.
        range.Start.GetFileLocation(out _, out _, out _, out var start);
        range.End.GetFileLocation(out _, out _, out _, out var end);
        return Encoding.UTF8.GetString(source, (int)start, (int)(end - start));
    }

    private static WgpuEnum ReadEnum(CXCursor cursor, string name)
        => new(name, "int", false, cursor.Children()
            .Where(static item => item.Kind == CXCursor_EnumConstantDecl)
            .Select(item => new WgpuEnumValue(
                WgpuNameTransforms.NormalizeEnumValueName(item.GetSpelling(), name + "_"),
                $"0x{checked((uint)item.EnumConstantDeclValue):X8}"))
            .ToArray());

    private static WgpuEnumValue ReadFlag(CXCursor cursor, string name, string flag)
    {
        using var value = cursor.Evaluate;
        if (value.Handle == IntPtr.Zero || value.Kind != CXEvalResultKind.CXEval_Int)
            throw new InvalidDataException($"Invalid flag value for {name}.");
        return new(WgpuNameTransforms.NormalizeEnumValueName(name, flag + "_"), $"0x{value.AsUnsigned:X16}");
    }

    private static WgpuStruct ReadStruct(CXCursor cursor, string name)
        => new(name, cursor.Children()
            .Where(static item => item.Kind == CXCursor_FieldDecl)
            .Select(static field => {
                if (field.IsBitField)
                    throw new InvalidDataException($"Unsupported WebGPU bitfield {field.GetSpelling()}.");
                return new WgpuField(WgpuNameTransforms.ToPascalCase(field.GetSpelling()), TypeName(field.Type));
            })
            .ToArray());

    private static WgpuFunction ReadFunction(CXCursor cursor, Dictionary<string, CXType> procs)
    {
        var name = cursor.GetSpelling();
        if (!procs.TryGetValue(name, out var proc) || proc.CanonicalType != cursor.Type.CanonicalType)
            throw new InvalidDataException($"Missing or incompatible function pointer for {name}.");
        procs.Remove(name);
        return new(name, TypeName(cursor.ResultType), Parameters(cursor));
    }

    private static WgpuParameter[] Parameters(CXCursor cursor)
        => cursor.Children()
            .Where(static item => item.Kind == CXCursor_ParmDecl)
            .Select(static item => new WgpuParameter(item.GetSpelling(), TypeName(item.Type)))
            .ToArray();

    private static string TypeName(CXType type)
    {
        var pointers = 0;
        while (type.kind == CXType_Pointer) {
            type = type.PointeeType;
            pointers++;
        }
        var name = type.kind switch {
            CXType_Typedef or CXType_Elaborated or CXType_Record or CXType_Enum => type.Declaration.GetSpelling(),
            CXType_Void => "void",
            CXType_Char_S or CXType_Char_U => "char",
            CXType_Int => "int",
            CXType_Float => "float",
            CXType_Double => "double",
            _ => throw new InvalidDataException($"Unsupported WebGPU type {type.GetSpelling()}.")
        };
        return name + new string('*', pointers);
    }
}
