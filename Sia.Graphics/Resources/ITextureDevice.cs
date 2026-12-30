namespace Sia.Graphics;

public interface ITextureDevice : IDevice
{
    public ITextureOwner CreateTexture(in TextureDesc desc);
}
