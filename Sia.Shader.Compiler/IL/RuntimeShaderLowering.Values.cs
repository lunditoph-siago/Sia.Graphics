using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using Sia.Shader.Compiler.Metadata;
using Sia.Shader.Compiler.Translation.IR;

namespace Sia.Shader.Compiler.IL;

internal sealed partial class RuntimeShaderLowering
{
    private readonly HashSet<string> _resolving = [];

    private ShaderType LocalType(KernelType type)
    {
        if (ValueTypes.TryEnum(metadata, type, out var underlying)) {
            return underlying switch {
                "System.UInt32" or "System.UInt16" or "System.Byte" => ShaderType.U32,
                "System.Int32" or "System.Int16" or "System.SByte" => ShaderType.I32,
                _ => throw Error(0, $"Unsupported underlying type '{underlying}' for enum '{type.Name}'.")
            };
        }
        if (!ValueTypes.TryStruct(metadata, type, out var definition))
            throw Error(0, $"Unsupported runtime local/parameter type {type.Key}.");
        if (!_resolving.Add(type.Key)) throw Error(0, $"Recursive shader struct '{type.Key}'.");
        var fields = ValueTypes.Fields(metadata, type, definition).Select(field => {
            if (field.Offset != null)
                throw Error(0, $"Explicit layout is unsupported for local type '{type.Key}'.");
            var member = Type(field.Type);
            if (member is not (ShaderType.Scalar or ShaderType.Vector or ShaderType.Matrix or ShaderType.Structure))
                throw Error(0, $"Unsupported shader field '{type.Key}.{field.Name}'.");
            return new StructMember(field.Name, member);
        }).ToArray();
        _resolving.Remove(type.Key);
        var structure = new ShaderType.Structure(Name("local"), fields) { IsLocal = true };
        _structures.Add(type.Key, structure);
        _module.Structures.Add(structure);
        return structure;
    }

    private IReadOnlyList<CilInstruction> ValueBody(ResolvedCall call)
    {
        var handle = (MethodDefinitionHandle)MetadataTokens.EntityHandle(call.MetadataToken);
        var method = metadata.GetMethodDefinition(handle);
        if (method.RelativeVirtualAddress == 0) throw Error(0, $"Missing shader method body for '{call.DeclaringType}.{call.Name}'.");
        var body = pe.GetMethodBody(method.RelativeVirtualAddress);
        if (body.ExceptionRegions.Length != 0) throw Error(0, "Exception regions are not supported.");
        return CilInstructionDecoder.Decode(body.GetILBytes() ?? throw Error(0, "Missing CIL."));
    }

    private string? FieldOf(ResolvedCall call, CilInstruction instruction)
    {
        var handle = MetadataTokens.EntityHandle(instruction.Operand.GetInt32(instruction.Offset));
        if (handle.Kind == HandleKind.FieldDefinition) {
            var field = metadata.GetFieldDefinition((FieldDefinitionHandle)handle);
            if (field.GetDeclaringType() == call.Owner.Definition) return metadata.GetString(field.Name);
        }
        if (handle.Kind == HandleKind.MemberReference) {
            var reference = metadata.GetMemberReference((MemberReferenceHandle)handle);
            if (reference.Parent.Kind == HandleKind.TypeSpecification &&
                metadata.GetTypeSpecification((TypeSpecificationHandle)reference.Parent)
                    .DecodeSignature(new KernelTypeProvider(), call.Context).Key == call.Owner.Key)
                return metadata.GetString(reference.Name);
        }
        return null;
    }

    // Only collapse an exact sequence of stores. A constructor can reorder arguments,
    // compute fields or have effects, in which case lower its CIL as an ordinary function.
    private bool DirectConstructor(ResolvedCall call, ShaderType.Structure structure)
    {
        if (call.ParameterCount != structure.Members.Count) return false;
        var il = ValueBody(call);
        if (il.Count != call.ParameterCount * 3 + 1 || il[^1].OpCode != OpCodes.Ret) return false;
        for (var i = 0; i < call.ParameterCount; i++) {
            var load = il[3 * i + 1];
            var store = il[3 * i + 2];
            if (il[3 * i].OpCode != OpCodes.Ldarg_0 ||
                load.OpCode.Name is not ("ldarg.1" or "ldarg.2" or "ldarg.3" or "ldarg.s" or "ldarg") ||
                load.VariableIndex != i + 1 || store.OpCode != OpCodes.Stfld ||
                FieldOf(call, store) is not { } field || ValueTypes.FieldName(field) != structure.Members[i].Name ||
                Type(call.Signature.ParameterTypes[i]) != structure.Members[i].Type) return false;
        }
        return true;
    }

    private bool AutoProperty(ResolvedCall call, Value receiver, Expression[] arguments, Stack<Value> stack, Block body)
    {
        var read = call.Name.StartsWith("get_", StringComparison.Ordinal) && arguments.Length == 0;
        var write = call.Name.StartsWith("set_", StringComparison.Ordinal) && arguments.Length == 1;
        if (!(read || write) || ValueType(receiver.Expression) is not ShaderType.Structure structure) return false;
        var il = ValueBody(call);
        var name = call.Name[4..];
        if (il.Count != (read ? 3 : 4) || il[0].OpCode != OpCodes.Ldarg_0 || il[^1].OpCode != OpCodes.Ret ||
            write && il[1].OpCode != OpCodes.Ldarg_1 || il[^2].OpCode != (read ? OpCodes.Ldfld : OpCodes.Stfld) ||
            FieldOf(call, il[^2]) != $"<{name}>k__BackingField") return false;
        var member = structure.Members.SingleOrDefault(m => m.Name == name);
        if (member is null) return false;
        var projection = new Expression.Member(receiver.Expression, name,
            receiver.Place ? Pointer(receiver.Expression, member.Type) : member.Type);
        if (read) stack.Push(Snapshot(receiver.Place ? new Expression.Load(projection) : projection, body));
        else if (receiver.Place) Store(projection, arguments[0], body);
        else return false;
        return true;
    }
}
