namespace Sia.Graphics.Reactive;

public sealed class RenderGraphRegistration(Action unregister) : IDisposable
{
    private Action? _unregister = unregister ?? throw new ArgumentNullException(nameof(unregister));

    public bool IsRegistered => _unregister != null;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _unregister, null) is not { } callback) return;
        try {
            callback();
        }
        catch {
            Interlocked.CompareExchange(ref _unregister, callback, null);
            throw;
        }
    }
}
