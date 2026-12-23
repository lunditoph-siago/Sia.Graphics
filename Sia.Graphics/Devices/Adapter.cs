using Sia.Shader.Artifacts;

namespace Sia.Graphics;

public readonly record struct AdapterId(ulong Value);

public readonly record struct DeviceId(ulong Instance, uint Generation)
{
    private static long s_Next;
    internal static DeviceId Create() => new(checked((ulong)Interlocked.Increment(ref s_Next)), 1);
}

public sealed record Adapter(AdapterId Id, string Name, string Vendor, ShaderTarget Target);

public readonly record struct DeviceRequest(bool Compute, bool Render, bool Present);

public readonly record struct Limits(
    ulong MaxBufferBytes,
    uint StorageAlignment,
    uint UniformAlignment,
    uint MaxGroupsX,
    uint MaxGroupsY,
    uint MaxGroupsZ);
