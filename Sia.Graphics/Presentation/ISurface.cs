using System.Diagnostics.CodeAnalysis;

namespace Sia.Graphics;

public interface ISurface : IDisposable
{
    public Format Format { get; }
    public void Resize(uint width, uint height);
    public bool TryAcquire([NotNullWhen(true)] out IFrame? frame);
}

public interface IFrame : IDisposable
{
    public TextureView<TextureId> Color { get; }
    public void Present(Ticket rendered);
}
