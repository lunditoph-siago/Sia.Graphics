using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using Sia.Shader.Compiler.Metadata;

namespace Sia.Shader.Compiler.IL;

public sealed class CilCallResolver(MetadataReader reader, IntrinsicCatalog intrinsics)
{
    private readonly Dictionary<int, ResolvedCall> _cache = [];

    public ResolvedCall Resolve(int token)
    {
        if (_cache.TryGetValue(token, out var cached)) {
            return cached;
        }

        var resolved = ResolveCore(token);
        _cache[token] = resolved;
        return resolved;
    }

    internal ResolvedCall Resolve(int token, GenericContext? context) =>
        context is null ? Resolve(token) : ResolveCore(token, context);

    internal bool IsValueConstructor(ResolvedCall call) =>
        call.Name == ".ctor" && call.IsInstance && call.ReturnsVoid &&
        ValueTypes.TryStruct(reader, call.Owner, out _);

    private ResolvedCall ResolveCore(int token, GenericContext? caller = null)
    {
        var handle = MetadataTokens.EntityHandle(token);
        var provider = new KernelTypeProvider();
        GenericContext? context = null;
        if (handle.Kind == HandleKind.MethodSpecification) {
            var specification = reader.GetMethodSpecification((MethodSpecificationHandle)handle);
            context = new([], specification.DecodeSignature(provider, caller));
            handle = specification.Method;
        }

        KernelType owner;
        string name;
        MethodSignature<KernelType> signature;
        if (handle.Kind == HandleKind.MemberReference) {
            var reference = reader.GetMemberReference((MemberReferenceHandle)handle);
            owner = reference.Parent.Kind == HandleKind.TypeSpecification
                ? reader.GetTypeSpecification((TypeSpecificationHandle)reference.Parent).DecodeSignature(provider, caller)
                : KernelType.Decode(reader, MetadataTokens.GetToken(reference.Parent));
            name = reader.GetString(reference.Name);
            if (!owner.Definition.IsNil && !owner.Arguments.IsEmpty) {
                context = new(owner.Arguments, context?.Method ?? []);
                handle = ResolveMember(owner, name, reference.DecodeMethodSignature(provider, null));
            }
            signature = reference.DecodeMethodSignature(provider, context);
        }
        else if (handle.Kind == HandleKind.MethodDefinition) {
            var definition = reader.GetMethodDefinition((MethodDefinitionHandle)handle);
            owner = KernelType.Local(reader, definition.GetDeclaringType());
            name = reader.GetString(definition.Name);
            signature = definition.DecodeSignature(provider, context);
        }
        else {
            throw new InvalidDataException($"Token 0x{token:x8} is not a method.");
        }

        var intrinsic = MathBinding.Resolve(owner.Name, name, signature)
            ?? intrinsics.Resolve(owner.Name, name, signature);
        return new ResolvedCall(MetadataTokens.GetToken(handle), owner.Name, name, signature, intrinsic) {
            Owner = owner, Context = context
        };
    }

    // Two overloads can have the same closed argument types. Match their open signatures.
    private MethodDefinitionHandle ResolveMember(KernelType owner, string name, MethodSignature<KernelType> signature)
    {
        foreach (var handle in reader.GetTypeDefinition(owner.Definition).GetMethods()) {
            var method = reader.GetMethodDefinition(handle);
            if (!reader.StringComparer.Equals(method.Name, name)) continue;
            var candidate = method.DecodeSignature(new KernelTypeProvider(), null);
            if (candidate.Header.Equals(signature.Header) &&
                candidate.GenericParameterCount == signature.GenericParameterCount &&
                candidate.ReturnType == signature.ReturnType &&
                candidate.ParameterTypes.SequenceEqual(signature.ParameterTypes))
                return handle;
        }
        throw new InvalidDataException($"Unknown shader member '{owner.Key}.{name}'.");

    }
}
