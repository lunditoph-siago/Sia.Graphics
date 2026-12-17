using System.Reflection.Metadata;

namespace Sia.Shader.Compiler.Metadata;

internal static class MetadataNames
{
    private const string k_ShaderNamespace = "Sia.Shader.";
    internal const string UInt3Name = k_ShaderNamespace + nameof(UInt3);
    internal const string Texture2DName = k_ShaderNamespace + nameof(Texture2D);
    internal const string Texture2DArrayName = k_ShaderNamespace + nameof(Texture2DArray);
    internal const string SamplerName = k_ShaderNamespace + nameof(Sampler);
    internal const string ReadOnlyStorageBufferName = k_ShaderNamespace + nameof(ReadOnlyStorageBuffer<>) + "`1";
    internal const string StorageBufferName = k_ShaderNamespace + nameof(StorageBuffer<>) + "`1";
    internal const string WorkgroupMemoryName = k_ShaderNamespace + nameof(WorkgroupMemory<>) + "`1";
    internal const string UniformBufferName = k_ShaderNamespace + "UniformBuffer`1";
    internal const string ComputeShaderAttributeName = k_ShaderNamespace + nameof(ComputeShaderAttribute);
    internal const string VertexShaderAttributeName = k_ShaderNamespace + nameof(VertexShaderAttribute);
    internal const string FragmentShaderAttributeName = k_ShaderNamespace + nameof(FragmentShaderAttribute);
    internal const string LocationAttributeName = k_ShaderNamespace + nameof(LocationAttribute);
    internal const string PositionAttributeName = k_ShaderNamespace + nameof(PositionAttribute);
    internal const string VertexIndexAttributeName = k_ShaderNamespace + nameof(VertexIndexAttribute);
    internal const string InstanceIndexAttributeName = k_ShaderNamespace + nameof(InstanceIndexAttribute);
    internal const string FragmentPositionAttributeName = k_ShaderNamespace + nameof(FragmentPositionAttribute);
    internal const string FrontFacingAttributeName = k_ShaderNamespace + nameof(FrontFacingAttribute);
    internal const string FragmentDepthAttributeName = k_ShaderNamespace + nameof(FragmentDepthAttribute);
    internal const string FlatAttributeName = k_ShaderNamespace + nameof(FlatAttribute);
    internal const string InterpolateAttributeName = k_ShaderNamespace + nameof(InterpolateAttribute);
    internal const string BufferLengthAttributeName = k_ShaderNamespace + nameof(BufferLengthAttribute);
    internal const string IntrinsicAttributeName = k_ShaderNamespace + nameof(IntrinsicAttribute);

    public static string GetTypeName(MetadataReader reader, EntityHandle handle) =>
        handle.Kind switch {
            HandleKind.TypeDefinition => GetTypeName(reader, (TypeDefinitionHandle)handle),
            HandleKind.TypeReference => GetTypeName(reader, (TypeReferenceHandle)handle),
            _ => $"<{handle.Kind}>"
        };

    public static string GetTypeName(MetadataReader reader, TypeDefinitionHandle handle)
    {
        var definition = reader.GetTypeDefinition(handle);
        var name = reader.GetString(definition.Name);
        var declaringType = definition.GetDeclaringType();
        return declaringType.IsNil
            ? Join(reader.GetString(definition.Namespace), name)
            : $"{GetTypeName(reader, declaringType)}+{name}";
    }

    public static string GetTypeName(MetadataReader reader, TypeReferenceHandle handle)
    {
        var reference = reader.GetTypeReference(handle);
        var name = reader.GetString(reference.Name);
        return reference.ResolutionScope.Kind == HandleKind.TypeReference
            ? $"{GetTypeName(reader, (TypeReferenceHandle)reference.ResolutionScope)}+{name}"
            : Join(reader.GetString(reference.Namespace), name);
    }

    public static string GetAttributeTypeName(
        MetadataReader reader,
        CustomAttribute attribute) =>
        attribute.Constructor.Kind switch {
            HandleKind.MemberReference => GetTypeName(
                reader,
                reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent),
            HandleKind.MethodDefinition => GetTypeName(
                reader,
                reader.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor)
                    .GetDeclaringType()),
            _ => string.Empty
        };

    private static string Join(string namespaceName, string typeName) =>
        string.IsNullOrEmpty(namespaceName) ? typeName : $"{namespaceName}.{typeName}";
}
