namespace Sia.Shader.Compiler.Model;

internal static class ShaderTypeLayout
{
    public static int GetAlignment(ShaderScalarType type) => type switch {
        ShaderScalarType.Int32 or ShaderScalarType.UInt32 or ShaderScalarType.Float32 => 4,
        ShaderScalarType.Int32x2 or ShaderScalarType.UInt32x2 or ShaderScalarType.Float32x2 => 8,
        ShaderScalarType.Int32x3 or ShaderScalarType.Int32x4 or
            ShaderScalarType.UInt32x3 or ShaderScalarType.UInt32x4 or
            ShaderScalarType.Float32x3 or ShaderScalarType.Float32x4 => 16,
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    public static int GetSize(ShaderScalarType type) => type switch {
        ShaderScalarType.Int32 or ShaderScalarType.UInt32 or ShaderScalarType.Float32 => 4,
        ShaderScalarType.Int32x2 or ShaderScalarType.UInt32x2 or ShaderScalarType.Float32x2 => 8,
        ShaderScalarType.Int32x3 or ShaderScalarType.UInt32x3 or ShaderScalarType.Float32x3 => 12,
        ShaderScalarType.Int32x4 or ShaderScalarType.UInt32x4 or ShaderScalarType.Float32x4 => 16,
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    public static int GetArrayStride(ShaderScalarType type) =>
        AlignUp(GetSize(type), GetAlignment(type));

    public static string GetName(ShaderScalarType type) => type switch {
        ShaderScalarType.Boolean => "boolean",
        ShaderScalarType.Int32 => "int32",
        ShaderScalarType.UInt32 => "uint32",
        ShaderScalarType.Float32 => "float32",
        ShaderScalarType.Int32x2 => "int32x2",
        ShaderScalarType.Int32x3 => "int32x3",
        ShaderScalarType.Int32x4 => "int32x4",
        ShaderScalarType.UInt32x2 => "uint32x2",
        ShaderScalarType.UInt32x3 => "uint32x3",
        ShaderScalarType.UInt32x4 => "uint32x4",
        ShaderScalarType.Float32x2 => "float32x2",
        ShaderScalarType.Float32x3 => "float32x3",
        ShaderScalarType.Float32x4 => "float32x4",
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    private static int AlignUp(int value, int alignment) =>
        checked((value + alignment - 1) / alignment * alignment);
}
