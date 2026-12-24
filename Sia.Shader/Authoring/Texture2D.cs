namespace Sia.Shader;

public readonly ref struct Texture2D
{
    [Intrinsic(IntrinsicKind.Texture2DLoad)]
    public float Load(int x, int y, uint component) =>
        throw new PlatformNotSupportedException(
            "Textures can only be accessed from a compiled shader.");

    [Intrinsic(IntrinsicKind.Texture2DLoad)]
    public float Load(int x, int y, int level, uint component) =>
        throw new PlatformNotSupportedException(
            "Textures can only be accessed from a compiled shader.");

    [Intrinsic(IntrinsicKind.Texture2DSampleLevel)]
    public float SampleLevel(
        Sampler sampler,
        float u,
        float v,
        float level,
        uint component) =>
        throw new PlatformNotSupportedException(
            "Textures can only be accessed from a compiled shader.");
}
