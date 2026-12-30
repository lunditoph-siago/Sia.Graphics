namespace Sia.Shader;

[AttributeUsage(AttributeTargets.Field)]
public sealed class InterpolateAttribute(
    InterpolationMode mode,
    InterpolationSampling sampling = InterpolationSampling.Center)
    : Attribute
{
    public InterpolationMode Mode { get; } = mode;
    public InterpolationSampling Sampling { get; } = sampling;
}
