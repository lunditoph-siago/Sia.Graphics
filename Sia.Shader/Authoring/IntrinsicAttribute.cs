namespace Sia.Shader;

[AttributeUsage(AttributeTargets.Method)]
public sealed class IntrinsicAttribute(IntrinsicKind kind) : Attribute
{
    public IntrinsicKind Kind { get; } = kind;
}
