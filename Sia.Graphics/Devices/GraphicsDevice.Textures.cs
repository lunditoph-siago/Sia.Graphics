namespace Sia.Graphics;

public abstract partial class GraphicsDevice<TBuffer, TCommands, TTexture>
{
    private readonly Dictionary<int, TextureOwner> _textures = [];

    protected abstract TTexture CreateTextureCore(in TextureDesc desc);
    protected abstract void DestroyTextureCore(TTexture texture);

    public ITextureOwner CreateTexture(in TextureDesc desc)
    {
        CheckIdle();
        const TextureUsage valid = TextureUsage.Sampled | TextureUsage.Attachment | TextureUsage.CopySrc | TextureUsage.CopyDst;
        if (desc.Width == 0 || desc.Height == 0 || desc.Layers == 0 || desc.Mips == 0
            || desc.Mips > 1 + System.Numerics.BitOperations.Log2(Math.Max(desc.Width, desc.Height))
            || !Enum.IsDefined(desc.Format) || desc.Usage == 0 || (desc.Usage & ~valid) != 0)
            throw new ArgumentOutOfRangeException(nameof(desc));

        var id = new TextureId(Id, checked(++_nextSlot), 1);
        var texture = CreateTextureCore(in desc);
        try {
            var owner = new TextureOwner(this, id, desc, texture);
            _textures.Add(id.Slot, owner);
            return owner;
        }
        catch {
            DestroyTextureCore(texture);
            throw;
        }
    }

    public TTexture GetTexture(TextureId id) => Resolve(id).Texture;

    private TextureOwner Resolve(TextureId id)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (id.Device != Id || !_textures.TryGetValue(id.Slot, out var owner) || id != owner.Id)
            throw new ArgumentException("The texture is stale or belongs to a different device.", nameof(id));
        if (owner.Chain?.Submitted == true)
            throw new InvalidOperationException("The frame has already been submitted.");
        return owner;
    }

    private TextureOwner ValidateTarget(in RenderTarget target)
    {
        var color = Resolve(target.Color.Id);
        var desc = color.Desc;
        var range = target.Color.Range;
        if (!desc.Usage.HasFlag(TextureUsage.Attachment) || desc.Format == Format.Depth32Float
            || range.Aspect != Aspect.Color || range.LayerCount != 1 || range.MipCount != 1
            || range.FirstLayer >= desc.Layers || range.FirstMip >= desc.Mips
            || !Enum.IsDefined(target.Load) || !Enum.IsDefined(target.Store))
            throw new ArgumentException("Expected a single color attachment.", nameof(target));
        return color;
    }

    private sealed class TextureOwner(GraphicsDevice<TBuffer, TCommands, TTexture> device,
        TextureId id, TextureDesc desc, TTexture texture, SwapChainBase? chain = null) : ITextureOwner
    {
        public TextureId Id { get; set; } = id;
        public TextureDesc Desc { get; set; } = desc;
        public TTexture Texture { get; set; } = texture;
        public SwapChainBase? Chain => chain;
        public HashSet<Subresources>? Discarded { get; set; }

        public void Dispose()
        {
            if (chain != null) throw new InvalidOperationException("The swap chain owns this image.");
            if (device._disposed || !device._textures.ContainsKey(Id.Slot)) return;
            device.CheckIdle();
            device._textures.Remove(Id.Slot);
            Discarded = null;
            device.Retire(() => device.DestroyTextureCore(Texture));
        }
    }
}
