namespace Sia.Graphics;

public interface ICopyBatch
{
    public void Upload<T>(in Slice<BufferId, T> destination, scoped ReadOnlySpan<T> source)
        where T : unmanaged;

    public void Copy(in Slice<BufferId, byte> source, in Slice<BufferId, byte> target);
}
