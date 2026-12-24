using System.Diagnostics.CodeAnalysis;

namespace Sia.Graphics;

public readonly record struct Ticket(DeviceId Device, uint Queue, ulong Value);

public interface IQueue
{
    public DeviceId Device { get; }

    public IBatch Begin();

    public bool IsComplete(Ticket ticket);

    public ValueTask WaitAsync(Ticket ticket, CancellationToken cancellation = default);
}

public interface IBatch : IDisposable
{
    public bool TryCompute([NotNullWhen(true)] out IComputeBatch? compute, IBindingValidation? expected = null);

    public bool TryRender([NotNullWhen(true)] out IRenderBatch? render, IBindingValidation? expected = null);

    public bool TryCopy([NotNullWhen(true)] out ICopyBatch? copy);

    public Ticket Submit(ReadOnlySpan<Ticket> waits = default);
}
