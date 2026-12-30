namespace Sia.Shader;

public readonly ref struct Texture2DArray
{
    [Intrinsic(IntrinsicKind.Texture2DArrayLoad)]
    public float Load(int x, int y, int layer, uint component) =>
        throw new PlatformNotSupportedException(
            "Texture arrays can only be accessed from a compiled shader.");

    [Intrinsic(IntrinsicKind.Texture2DArrayLoad)]
    public float Load(int x, int y, int layer, int level, uint component) =>
        throw new PlatformNotSupportedException(
            "Texture arrays can only be accessed from a compiled shader.");

    [Intrinsic(IntrinsicKind.Texture2DArraySampleLevel)]
    public float SampleLevel(
        Sampler sampler,
        float u,
        float v,
        float layer,
        uint component) =>
        throw new PlatformNotSupportedException(
            "Texture arrays can only be accessed from a compiled shader.");

    [Intrinsic(IntrinsicKind.Texture2DArraySampleLevel)]
    public float SampleLevel(
        Sampler sampler,
        float u,
        float v,
        float layer,
        float level,
        uint component) =>
        throw new PlatformNotSupportedException(
            "Texture arrays can only be accessed from a compiled shader.");
}
