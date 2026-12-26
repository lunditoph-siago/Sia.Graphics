using System.Collections.Immutable;
using System.Reflection.Metadata;

namespace Sia.Shader.Compiler.Metadata;

internal sealed class KernelTypeProvider : ISignatureTypeProvider<KernelType, object?>
{
    public KernelType GetArrayType(KernelType elementType, ArrayShape shape) =>
        new("System.Array", elementType);

    public KernelType GetByReferenceType(KernelType elementType) =>
        elementType with { IsByReference = true };

    public KernelType GetFunctionPointerType(MethodSignature<KernelType> signature) =>
        new("System.FunctionPointer");

    public KernelType GetGenericInstantiation(
        KernelType genericType,
        ImmutableArray<KernelType> typeArguments) =>
        genericType.Name is MetadataNames.k_ReadOnlyStorageBufferName or
            MetadataNames.k_StorageBufferName or
            MetadataNames.k_WorkgroupMemoryName && typeArguments.Length == 1
            ? new(genericType.Name, typeArguments[0])
            : genericType with { Arguments = typeArguments };

    public KernelType GetGenericMethodParameter(object? genericContext, int index) =>
        genericContext is GenericContext context && index < context.Method.Length
            ? context.Method[index] : new($"!!{index}");

    public KernelType GetGenericTypeParameter(object? genericContext, int index)
    {
        var types = genericContext switch {
            GenericContext context => context.Type,
            ImmutableArray<KernelType> arguments => arguments,
            _ => []
        };
        return index < types.Length ? types[index] : new($"!{index}");
    }

    public KernelType GetModifiedType(
        KernelType modifier,
        KernelType unmodifiedType,
        bool isRequired) => unmodifiedType;

    public KernelType GetPinnedType(KernelType elementType) => elementType;

    public KernelType GetPointerType(KernelType elementType) =>
        new("System.Pointer", elementType);

    public KernelType GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode switch {
        PrimitiveTypeCode.Void => KernelType.Void,
        PrimitiveTypeCode.Boolean => new("System.Boolean"),
        PrimitiveTypeCode.Int32 => new("System.Int32"),
        PrimitiveTypeCode.UInt32 => new("System.UInt32"),
        PrimitiveTypeCode.Int64 => new("System.Int64"),
        PrimitiveTypeCode.UInt64 => new("System.UInt64"),
        PrimitiveTypeCode.Single => new("System.Single"),
        PrimitiveTypeCode.Double => new("System.Double"),
        _ => new($"System.{typeCode}")
    };

    public KernelType GetSZArrayType(KernelType elementType) =>
        new("System.Array", elementType);

    public KernelType GetTypeFromDefinition(
        MetadataReader reader,
        TypeDefinitionHandle handle,
        byte rawTypeKind) => KernelType.Local(reader, handle);

    public KernelType GetTypeFromReference(
        MetadataReader reader,
        TypeReferenceHandle handle,
        byte rawTypeKind) => new(MetadataNames.GetTypeName(reader, handle));

    public KernelType GetTypeFromSpecification(
        MetadataReader reader,
        object? genericContext,
        TypeSpecificationHandle handle,
        byte rawTypeKind) =>
        reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);
}

internal sealed record GenericContext(ImmutableArray<KernelType> Type, ImmutableArray<KernelType> Method);
