namespace Sia.Shader;

public static partial class Gpu
{
    public static uint VertexIndex {
        [Intrinsic(IntrinsicKind.VertexIndex)]
        get => throw CreatePlatformException();
    }

    public static uint InstanceIndex {
        [Intrinsic(IntrinsicKind.InstanceIndex)]
        get => throw CreatePlatformException();
    }

    [Intrinsic(IntrinsicKind.GetInput)]
    public static float GetInput(uint location, uint component) =>
        throw CreatePlatformException();

    [Intrinsic(IntrinsicKind.GetFlatInput)]
    public static float GetFlatInput(uint location, uint component) =>
        throw CreatePlatformException();

    [Intrinsic(IntrinsicKind.GetFragmentPosition)]
    public static float GetFragmentPosition(uint component) =>
        throw CreatePlatformException();

    [Intrinsic(IntrinsicKind.Discard)]
    public static void Discard() =>
        throw CreatePlatformException();

    [Intrinsic(IntrinsicKind.SetPosition)]
    public static void SetPosition(float x, float y, float z, float w) =>
        throw CreatePlatformException();

    [Intrinsic(IntrinsicKind.SetOutput)]
    public static void SetOutput(
        uint location,
        float x,
        float y,
        float z,
        float w) =>
        throw CreatePlatformException();

    [Intrinsic(IntrinsicKind.SetFlatOutput)]
    public static void SetFlatOutput(
        uint location,
        float x,
        float y,
        float z,
        float w) =>
        throw CreatePlatformException();
}
