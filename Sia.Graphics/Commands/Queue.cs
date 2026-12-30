namespace Sia.Graphics;

public readonly record struct Ticket(DeviceId Device, uint Queue, ulong Value);

public interface IQueue
{
    public IBatch Begin();

    public bool IsComplete(Ticket ticket);

    public ValueTask WaitAsync(Ticket ticket, CancellationToken cancellation = default);
}

public interface IBatch : IDisposable, ICopyBatch, IComputeBatch, IRenderBatch
{
    public Ticket Submit(ReadOnlySpan<Ticket> waits = default);
}
