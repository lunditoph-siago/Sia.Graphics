namespace Sia.Shader;

public static partial class Gpu
{
    public static UInt3 GlobalInvocationId {
        [Intrinsic(IntrinsicKind.GlobalInvocationId)]
        get => throw CreatePlatformException();
    }

    public static UInt3 LocalInvocationId {
        [Intrinsic(IntrinsicKind.LocalInvocationId)]
        get => throw CreatePlatformException();
    }

    public static UInt3 WorkGroupId {
        [Intrinsic(IntrinsicKind.WorkGroupId)]
        get => throw CreatePlatformException();
    }

    [Intrinsic(IntrinsicKind.Barrier)]
    public static void Barrier() =>
        throw CreatePlatformException();

    private static PlatformNotSupportedException CreatePlatformException() =>
        new("GPU intrinsics can only be used from a compiled compute shader.");
}
