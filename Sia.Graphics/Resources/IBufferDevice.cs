namespace Sia.Graphics;

public interface IBufferDevice : IDevice
{
    public IBufferOwner CreateBuffer(in BufferDesc desc);
}
