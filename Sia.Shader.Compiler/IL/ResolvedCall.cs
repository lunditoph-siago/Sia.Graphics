using System.Reflection.Metadata;
using Sia.Shader.Compiler.Metadata;

namespace Sia.Shader.Compiler.IL;

public sealed record ResolvedCall(
    int MetadataToken,
    string DeclaringType,
    string Name,
    MethodSignature<KernelType> Signature,
    IntrinsicKind? Intrinsic)
{
    internal KernelType Owner { get; init; } = new(DeclaringType);
    internal GenericContext? Context { get; init; }

    public int ParameterCount => Signature.ParameterTypes.Length;

    public bool IsInstance => Signature.Header.IsInstance;

    public bool ReturnsVoid => Signature.ReturnType.Name == "System.Void";
}
