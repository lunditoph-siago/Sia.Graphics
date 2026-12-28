namespace Sia.Graphics;

public interface ICopyBatch
{
    /// <summary>Snapshot the source now and write the destination in command order on submission.</summary>
    public void Upload<T>(in Slice<BufferId, T> destination, scoped ReadOnlySpan<T> source)
        where T : unmanaged;

    public void Copy(in Slice<BufferId, byte> source, in Slice<BufferId, byte> target);
}
