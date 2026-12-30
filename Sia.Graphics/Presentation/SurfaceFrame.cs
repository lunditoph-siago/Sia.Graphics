using System.Numerics;

namespace Sia.Graphics;

public readonly ref struct SurfaceFrame
{
    private readonly SwapChain? _chain;
    private readonly TextureId _id;
    private readonly TextureDesc _desc;

    internal SurfaceFrame(SwapChain chain, TextureId id, TextureDesc desc)
    {
        _chain = chain;
        _id = id;
        _desc = desc;
    }

    private SwapChain Chain => _chain ?? throw new InvalidOperationException("No frame was acquired.");

    public TextureView<TextureId> Color {
        get {
            Chain.Require(_id);
            return new(_id, new(Aspect.Color));
        }
    }

    public TextureDesc Desc {
        get {
            Chain.Require(_id);
            return _desc;
        }
    }

    public uint Width => Desc.Width;
    public uint Height => Desc.Height;
    public Format Format => Desc.Format;

    public RenderTarget Clear(Vector4 color = default)
        => new(Color, LoadOp.Clear, ClearColor: color);

    public RenderTarget Load()
        => new(Color, LoadOp.Load);

    public FrameStatus Present(Ticket rendered) => Chain.Present(_id, rendered);

    public void Dispose() => _chain?.Discard(_id);
}
