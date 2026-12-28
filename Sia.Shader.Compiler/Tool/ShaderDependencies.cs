using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using Sia.Shader.Compiler.IL;
using Sia.Shader.Compiler.Metadata;
using Sia.Shader.Compiler.Model;

namespace Sia.Shader.Compiler.Tool;

// Follow the same closed calls as the lowerer. A token alone is not a stable
// identity across assemblies, and module IDs change even for unrelated edits.
internal sealed class ShaderDependencies(PEReader pe, IntrinsicCatalog intrinsics)
{
    private readonly MetadataReader _reader = pe.GetMetadataReader();
    private readonly CilCallResolver _calls = new(pe.GetMetadataReader(), intrinsics);
    private readonly KernelTypeProvider _types = new();

    public string? Fingerprint(ShaderKernel entry, ShaderKernel? fragment)
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        var declarations = new HashSet<TypeDefinitionHandle>();
        var methods = new HashSet<(int Token, string Owner, string Arguments)>();
        var active = new HashSet<int>();
        try {
            Visit(entry.MetadataToken, null, root: true);
            if (fragment != null) Visit(fragment.MetadataToken, null, root: true);
        }
        catch (Exception e) when (e is InvalidDataException or BadImageFormatException or NotSupportedException) {
            // Dependency discovery is optional. Leave validation and diagnostics to the compiler.
            return null;
        }
        return Convert.ToHexString(SHA256.HashData(buffer.GetBuffer().AsSpan(0, (int)buffer.Length)));

        void Visit(int token, GenericContext? caller, bool root = false)
        {
            var call = _calls.Resolve(token, caller);
            writer.Write(call.DeclaringType);
            writer.Write(call.Name);
            writer.Write(call.Signature.Header.RawValue);
            writer.Write(call.Signature.GenericParameterCount);
            Type(call.Owner);
            Type(call.Signature.ReturnType);
            writer.Write(call.ParameterCount);
            foreach (var type in call.Signature.ParameterTypes) Type(type);
            var context = call.Context;
            var arguments = context?.Method ?? [];
            writer.Write(arguments.Length);
            foreach (var type in arguments) Type(type);
            var handle = MetadataTokens.EntityHandle(call.MetadataToken);
            if (handle.Kind != HandleKind.MethodDefinition || (!root && call.Intrinsic != null)) return;
            // Check the open method too: F<T> calling F<Pair<T>> never repeats a closed key.
            if (active.Contains(call.MetadataToken)) throw new InvalidDataException("Recursive shader helper.");
            var id = (call.MetadataToken, call.Owner.Key, string.Join(",", arguments.Select(t => t.Key)));
            if (!methods.Add(id)) return;
            active.Add(call.MetadataToken);
            var method = _reader.GetMethodDefinition((MethodDefinitionHandle)handle);
            writer.Write((int)method.Attributes);
            writer.Write((int)method.ImplAttributes);
            Attributes(method.GetCustomAttributes());
            writer.Write(method.GetParameters().Count);
            foreach (var param in method.GetParameters()) {
                var parameter = _reader.GetParameter(param);
                writer.Write(parameter.SequenceNumber);
                writer.Write(_reader.GetString(parameter.Name));
                Attributes(parameter.GetCustomAttributes());
            }

            var body = pe.GetMethodBody(method.RelativeVirtualAddress);
            if (body.ExceptionRegions.Length != 0) throw new InvalidDataException("Exception regions are not supported.");
            var locals = body.LocalSignature.IsNil ? [] :
                _reader.GetStandaloneSignature(body.LocalSignature).DecodeLocalSignature(_types, context);
            writer.Write(locals.Length);
            foreach (var local in locals) Type(local);
            var il = body.GetILBytes() ?? throw new InvalidDataException("Missing CIL.");
            writer.Write(il.Length);
            writer.Write(il);
            foreach (var op in CilInstructionDecoder.Decode(il)) {
                if (op.OpCode.OperandType == OperandType.InlineMethod)
                    Visit(op.Operand.GetInt32(op.Offset), context);
                else if (op.OpCode.OperandType == OperandType.InlineField) {
                    var field = MetadataTokens.EntityHandle(op.Operand.GetInt32(op.Offset));
                    if (field.Kind == HandleKind.FieldDefinition) {
                        var definition = _reader.GetFieldDefinition((FieldDefinitionHandle)field);
                        writer.Write(_reader.GetString(definition.Name));
                        Type(KernelType.Local(_reader, definition.GetDeclaringType()));
                    }
                    else {
                        var reference = _reader.GetMemberReference((MemberReferenceHandle)field);
                        writer.Write(_reader.GetString(reference.Name));
                        Type(KernelType.Decode(_reader, MetadataTokens.GetToken(reference.Parent)));
                    }
                }
                else if (op.OpCode.OperandType == OperandType.InlineType)
                    Type(KernelType.Decode(_reader, op.Operand.GetInt32(op.Offset)));
                else if (op.OpCode.OperandType is OperandType.InlineString or OperandType.InlineTok or OperandType.InlineSig)
                    throw new NotSupportedException("Untracked shader metadata.");
            }
            active.Remove(call.MetadataToken);
        }

        void Type(KernelType type)
        {
            writer.Write(type.Key);
            writer.Write(type.IsByReference);
            if (type.ElementType != null) Type(type.ElementType);
            foreach (var argument in type.Arguments) Type(argument);
            if (type.Definition.IsNil || !declarations.Add(type.Definition)) return;
            var definition = _reader.GetTypeDefinition(type.Definition);
            writer.Write((int)definition.Attributes);
            writer.Write(definition.GetLayout().PackingSize);
            writer.Write(definition.GetLayout().Size);
            writer.Write(MetadataNames.GetTypeName(_reader, definition.BaseType));
            writer.Write(definition.GetGenericParameters().Count);
            Attributes(definition.GetCustomAttributes());
            foreach (var handle in definition.GetFields()) {
                var field = _reader.GetFieldDefinition(handle);
                if ((field.Attributes & System.Reflection.FieldAttributes.Static) != 0) continue;
                writer.Write(_reader.GetString(field.Name));
                writer.Write(field.GetOffset());
                Attributes(field.GetCustomAttributes());
                Type(field.DecodeSignature(_types, null));
            }
        }

        void Attributes(CustomAttributeHandleCollection attributes)
        {
            writer.Write(attributes.Count);
            foreach (var handle in attributes) {
                var attribute = _reader.GetCustomAttribute(handle);
                writer.Write(MetadataNames.GetAttributeTypeName(_reader, attribute));
                var bytes = _reader.GetBlobBytes(attribute.Value);
                writer.Write(bytes.Length);
                writer.Write(bytes);
            }
        }
    }
}
