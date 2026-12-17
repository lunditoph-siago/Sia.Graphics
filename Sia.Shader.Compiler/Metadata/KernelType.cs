using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

namespace Sia.Shader.Compiler.Metadata;

public sealed record KernelType(
    string Name,
    KernelType? ElementType = null,
    bool IsByReference = false)
{
    public static KernelType Void { get; } = new("System.Void");

    public static KernelType Decode(MetadataReader reader, int token)
    {
        var handle = MetadataTokens.EntityHandle(token);
        return handle.Kind switch {
            HandleKind.TypeDefinition or HandleKind.TypeReference => new(MetadataNames.GetTypeName(reader, handle)),
            HandleKind.TypeSpecification => reader.GetTypeSpecification(
                    (TypeSpecificationHandle)handle)
                .DecodeSignature(new KernelTypeProvider(), genericContext: null),
            _ => throw new InvalidDataException($"Token 0x{token:x8} is not a type.")
        };
    }

    public static ImmutableArray<KernelType> DecodeLocals(MetadataReader reader, StandaloneSignatureHandle signature)
        => signature.IsNil ? [] : reader.GetStandaloneSignature(signature).DecodeLocalSignature(new KernelTypeProvider(), null);
}
