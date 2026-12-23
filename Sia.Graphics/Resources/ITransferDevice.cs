namespace Sia.Graphics;

public interface ITransferDevice : IDevice
{
    public Ticket Upload<T>(
        in Slice<BufferId, T> destination,
        scoped ReadOnlySpan<T> source)
        where T : unmanaged;

    public ValueTask ReadAsync<T>(
        Slice<BufferId, T> source,
        Memory<T> destination,
        Ticket ready,
        CancellationToken cancellation = default)
        where T : unmanaged;
}
