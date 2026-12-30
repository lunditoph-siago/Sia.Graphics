namespace Sia.Shader.Compiler.Model;

public sealed record StageIoField(
    string Name,
    int MetadataToken,
    StageIoKind Kind,
    ShaderScalarType Type,
    uint? Location = null,
    InterpolationMode? Interpolation = null,
    InterpolationSampling? Sampling = null)
{
    public string? EnumType { get; internal init; }

    public bool Flat => Interpolation == InterpolationMode.Flat;
}
