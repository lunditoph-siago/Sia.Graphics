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

    internal TypeDefinitionHandle Definition { get; init; }
    internal ImmutableArray<KernelType> Arguments { get; init; } = [];
    internal string Key => ElementType is not null ? $"{Name}<{ElementType.Key}>" :
        Arguments.IsEmpty ? Name : $"{Name}<{string.Join(",", Arguments.Select(a => a.Key))}>";

    // Definition handles are reader-local. Intrinsic signatures compare a reference
    // in the kernel with the corresponding definition in Sia.Shader.
    public bool Equals(KernelType? other) =>
        other is not null && Name == other.Name && IsByReference == other.IsByReference &&
        ElementType == other.ElementType && Arguments.SequenceEqual(other.Arguments);

    internal static bool SignatureMatches(MethodSignature<KernelType> candidate, MethodSignature<KernelType> target) =>
        candidate.Header.Equals(target.Header) &&
        candidate.GenericParameterCount == target.GenericParameterCount &&
        candidate.RequiredParameterCount == target.RequiredParameterCount &&
        candidate.ReturnType == target.ReturnType &&
        candidate.ParameterTypes.SequenceEqual(target.ParameterTypes);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Name);
        hash.Add(IsByReference);
        hash.Add(ElementType);
        foreach (var argument in Arguments) hash.Add(argument);
        return hash.ToHashCode();
    }

    internal static KernelType Local(MetadataReader reader, TypeDefinitionHandle handle) =>
        new(MetadataNames.GetTypeName(reader, handle)) { Definition = handle };

    public static KernelType Decode(MetadataReader reader, int token)
    {
        var handle = MetadataTokens.EntityHandle(token);
        return handle.Kind switch {
            HandleKind.TypeDefinition => Local(reader, (TypeDefinitionHandle)handle),
            HandleKind.TypeReference => new(MetadataNames.GetTypeName(reader, handle)),
            HandleKind.TypeSpecification => reader.GetTypeSpecification(
                    (TypeSpecificationHandle)handle)
                .DecodeSignature(new KernelTypeProvider(), genericContext: null),
            _ => throw new InvalidDataException($"Token 0x{token:x8} is not a type.")
        };
    }

    public static ImmutableArray<KernelType> DecodeLocals(MetadataReader reader, StandaloneSignatureHandle signature)
        => signature.IsNil ? [] : reader.GetStandaloneSignature(signature).DecodeLocalSignature(new KernelTypeProvider(), null);
}
