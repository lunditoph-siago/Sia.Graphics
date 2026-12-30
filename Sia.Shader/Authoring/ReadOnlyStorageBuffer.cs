namespace Sia.Shader;

public readonly struct ReadOnlyStorageBuffer<T>(ReadOnlyMemory<T> memory)
    where T : unmanaged
{
    public ReadOnlyStorageBuffer(T[] array)
        : this((array ?? throw new ArgumentNullException(nameof(array))).AsMemory())
    {
    }

    public ref readonly T this[uint index] {
        [Intrinsic(IntrinsicKind.BufferIndex)]
        get => ref memory.Span[unchecked((int)index)];
    }
}
