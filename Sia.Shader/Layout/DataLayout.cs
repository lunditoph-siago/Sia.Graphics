using System.Numerics;

namespace Sia.Shader.Layout;

public enum ScalarKind
{
    Float32,
    Int32,
    UInt32
}

public readonly record struct FieldLayout(
    string Path, ScalarKind Scalar, int Components, int ByteOffset);

public sealed class DataLayout
{
    private readonly FieldLayout[] _fields;

    private DataLayout(int byteSize, int alignment, int stride, FieldLayout[] fields)
        => (ByteSize, Alignment, Stride, _fields) = (byteSize, alignment, stride, fields);

    public int ByteSize { get; }
    public int Alignment { get; }
    public int Stride { get; }
    public ReadOnlySpan<FieldLayout> GetFields() => _fields;

    public static DataLayout Create(int byteSize, int alignment, int stride,
        ReadOnlySpan<FieldLayout> fields)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(byteSize);
        if (!BitOperations.IsPow2(alignment) || byteSize % alignment != 0)
            throw new ArgumentException("Expected power-of-two alignment and a padded size.", nameof(alignment));
        if (stride < byteSize || stride % alignment != 0)
            throw new ArgumentOutOfRangeException(nameof(stride));

        var ordered = fields.ToArray();
        Array.Sort(ordered, static (a, b) => a.ByteOffset.CompareTo(b.ByteOffset));
        var paths = new HashSet<string>(StringComparer.Ordinal);
        var end = 0;
        foreach (var field in ordered) {
            if (string.IsNullOrWhiteSpace(field.Path) || !paths.Add(field.Path)
                || !Enum.IsDefined(field.Scalar) || field.Components is < 1 or > 4
                || field.ByteOffset < end || field.ByteOffset % sizeof(uint) != 0
                || field.ByteOffset > byteSize - field.Components * sizeof(uint))
                throw new ArgumentException($"Invalid or overlapping field '{field.Path}'.", nameof(fields));
            end = field.ByteOffset + field.Components * sizeof(uint);
        }
        return new(byteSize, alignment, stride, ordered);
    }

    public bool Matches(DataLayout other) =>
        ByteSize == other.ByteSize && Alignment == other.Alignment && Stride == other.Stride
        && GetFields().SequenceEqual(other.GetFields());
}
