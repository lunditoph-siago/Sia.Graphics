namespace Sia.Graphics;

public readonly record struct DeviceId(ulong Instance, uint Generation)
{
    private static long s_Next;
    internal static DeviceId Create() => new(checked((ulong)Interlocked.Increment(ref s_Next)), 1);
}

public readonly record struct Limits(
    ulong MaxBufferBytes,
    uint StorageAlignment,
    uint UniformAlignment,
    uint MaxGroupsX,
    uint MaxGroupsY,
    uint MaxGroupsZ);
