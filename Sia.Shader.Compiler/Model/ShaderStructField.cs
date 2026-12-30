namespace Sia.Shader.Compiler.Model;

public sealed record ShaderStructField(
    string Name,
    ShaderScalarType Type)
{
    public ShaderStructType? Structure { get; init; }
}
