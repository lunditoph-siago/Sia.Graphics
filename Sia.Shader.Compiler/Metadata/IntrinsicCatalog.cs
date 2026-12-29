using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;

namespace Sia.Shader.Compiler.Metadata;

public sealed class IntrinsicCatalog : IDisposable
{
    private static readonly string s_AssemblyFileName = typeof(Gpu).Assembly.GetName().Name + ".dll";

    private readonly Stream? _stream;
    private readonly PEReader? _peReader;
    private readonly MetadataReader? _reader;
    private readonly Dictionary<(string DeclaringType, string Name),
        List<(MethodSignature<KernelType> Signature, IntrinsicKind? Kind)>> _cache = [];

    private IntrinsicCatalog(Stream? stream, PEReader? peReader, MetadataReader? reader)
    {
        _stream = stream;
        _peReader = peReader;
        _reader = reader;
    }

    public static string GetAssemblyPath(string shaderAssemblyPath)
        => Path.Combine(Path.GetDirectoryName(shaderAssemblyPath) ?? string.Empty, s_AssemblyFileName);

    public static IntrinsicCatalog Open(string shaderAssemblyPath)
    {
        var corePath = GetAssemblyPath(shaderAssemblyPath);
        if (!File.Exists(corePath)) {
            return new IntrinsicCatalog(null, null, null);
        }

        var stream = File.OpenRead(corePath);
        var peReader = new PEReader(stream, PEStreamOptions.PrefetchEntireImage);
        return new IntrinsicCatalog(stream, peReader, peReader.GetMetadataReader());
    }

    public static IntrinsicCatalog Open(ReadOnlyMemory<byte> assemblyImage)
        => OpenOwned(assemblyImage.ToArray());

    internal static IntrinsicCatalog OpenOwned(byte[] assemblyImage)
    {
        if (assemblyImage.Length == 0) return new IntrinsicCatalog(null, null, null);
        var peReader = new PEReader(ImmutableCollectionsMarshal.AsImmutableArray(assemblyImage));
        try {
            return new IntrinsicCatalog(null, peReader, peReader.GetMetadataReader());
        }
        catch {
            peReader.Dispose();
            throw;
        }
    }

    public IntrinsicKind? Resolve(
        string declaringType,
        string name,
        MethodSignature<KernelType> signature)
    {
        if (_reader is null) {
            return null;
        }

        // A session sees multiple closed signatures. Use the same comparison on hits and misses.
        var key = (declaringType, name);
        if (!_cache.TryGetValue(key, out var overloads)) {
            _cache.Add(key, overloads = []);
        }
        foreach (var candidate in overloads) {
            if (KernelType.SignatureMatches(candidate.Signature, signature)) return candidate.Kind;
        }

        var kind = ResolveCore(declaringType, name, signature);
        overloads.Add((signature, kind));
        return kind;
    }

    private IntrinsicKind? ResolveCore(
        string declaringType,
        string name,
        MethodSignature<KernelType> signature)
    {
        var reader = _reader!;
        foreach (var typeHandle in reader.TypeDefinitions) {
            if (MetadataNames.GetTypeName(reader, typeHandle) != declaringType) {
                continue;
            }

            var type = reader.GetTypeDefinition(typeHandle);
            foreach (var methodHandle in type.GetMethods()) {
                var method = reader.GetMethodDefinition(methodHandle);
                if (reader.GetString(method.Name) != name) {
                    continue;
                }

                var candidate = method.DecodeSignature(new KernelTypeProvider(), genericContext: null);
                if (!KernelType.SignatureMatches(candidate, signature)) {
                    continue;
                }

                return FindIntrinsicKind(reader, method);
            }
        }

        return null;
    }

    private static IntrinsicKind? FindIntrinsicKind(MetadataReader reader, MethodDefinition method)
    {
        foreach (var attributeHandle in method.GetCustomAttributes()) {
            var attribute = reader.GetCustomAttribute(attributeHandle);
            if (MetadataNames.GetAttributeTypeName(reader, attribute) != MetadataNames.k_IntrinsicAttributeName) {
                continue;
            }

            var value = attribute.DecodeValue(new CustomAttributeTypeProvider());
            return (IntrinsicKind)Convert.ToInt32(value.FixedArguments[0].Value);
        }

        return null;
    }

    public void Dispose()
    {
        _peReader?.Dispose();
        _stream?.Dispose();
    }
}
