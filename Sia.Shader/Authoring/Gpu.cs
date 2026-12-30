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

    [Intrinsic(IntrinsicKind.BarrierAsync)]
    public static ValueTask BarrierAsync() =>
        throw CreatePlatformException();

    [Intrinsic(IntrinsicKind.StorageBarrierAsync)]
    public static ValueTask StorageBarrierAsync() =>
        throw CreatePlatformException();

    [Intrinsic(IntrinsicKind.SuspendAsync)]
    public static ValueTask SuspendAsync() =>
        throw CreatePlatformException();

    private static PlatformNotSupportedException CreatePlatformException() =>
        new("GPU intrinsics can only be used from a compiled compute shader.");
}
