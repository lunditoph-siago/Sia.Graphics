namespace Sia.Graphics.Reactive;

public sealed class RenderGraphRegistration : IDisposable
{
    private Action? _unregister;

    public RenderGraphRegistration(Action unregister)
    {
        ArgumentNullException.ThrowIfNull(unregister);
        _unregister = unregister;
    }

    public bool IsRegistered => _unregister != null;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _unregister, null) is not { } unregister) return;
        try {
            unregister();
        }
        catch {
            Interlocked.CompareExchange(ref _unregister, unregister, null);
            throw;
        }
    }
}
