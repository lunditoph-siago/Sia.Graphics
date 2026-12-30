using System.Runtime.CompilerServices;

namespace Sia.Graphics;

[Flags]
public enum BufferUsage
{
    None = 0,
    Storage = 1,
    CopySrc = 2,
    CopyDst = 4,
    Readback = 8,
    Indirect = 16
}

public readonly record struct BufferId(DeviceId Device, int Slot, uint Generation);

public readonly record struct BufferDesc(ulong ByteLength, BufferUsage Usage);

public readonly record struct Slice<TId, T>(TId Id, ulong First, ulong Length)
    where T : unmanaged
{
    public Slice<TId, T> Subslice(ulong first, ulong length)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(first, Length);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, Length - first);
        return new(Id, checked(First + first), length);
    }

    public Slice<TId, byte> AsBytes()
    {
        var size = (ulong)Unsafe.SizeOf<T>();
        return new(Id, checked(First * size), checked(Length * size));
    }
}

public interface IBufferOwner : IDisposable
{
    public BufferId Id { get; }
    public BufferDesc Desc { get; }
}
