namespace Sia.Graphics;

public interface IDevice : IAsyncDisposable
{
    public DeviceId Id { get; }
    public Limits Limits { get; }
    public bool IsLost { get; }
}
