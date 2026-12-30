using System.Runtime.CompilerServices;

namespace Sia.Graphics;

public static class BufferExtensions
{
    public static Slice<BufferId, T> Slice<T>(this IBufferOwner buffer)
        where T : unmanaged
    {
        var size = (ulong)Unsafe.SizeOf<T>();
        if (buffer.Desc.ByteLength % size != 0)
            throw new ArgumentException("The buffer does not contain a whole number of elements.", nameof(buffer));
        return new(buffer.Id, 0, buffer.Desc.ByteLength / size);
    }

    public static void Copy<T>(this ICopyBatch batch, in Slice<BufferId, T> source, in Slice<BufferId, T> destination)
        where T : unmanaged
        => batch.Copy(source.AsBytes(), destination.AsBytes());
}
