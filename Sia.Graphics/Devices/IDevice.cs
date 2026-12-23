namespace Sia.Graphics;

public interface IDevice : IAsyncDisposable
{
    public DeviceId Id { get; }
    public Limits Limits { get; }
    public IQueue Queue { get; }
    public bool IsLost { get; }
}
