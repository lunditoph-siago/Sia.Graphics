namespace Sia.Shader;

[AttributeUsage(AttributeTargets.Parameter)]
public sealed class BufferLengthAttribute : Attribute
{
    public BufferLengthAttribute(int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length);
        Length = length;
    }

    public int Length { get; }
}
