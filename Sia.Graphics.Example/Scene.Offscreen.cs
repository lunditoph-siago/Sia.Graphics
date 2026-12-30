#if !BROWSER
using System.Numerics;

namespace Sia.Graphics.Example;

internal sealed partial class Scene
{
    public const int Width = 960;
    public const int Height = 540;

    public static Task<uint[]> RenderAsync(IGraphicsDevice device)
        => RenderAsync(device, new(Width, Height));

    public static async Task<uint[]> RenderAsync(IGraphicsDevice device, PixelSize size)
    {
        if (size.IsEmpty) throw new ArgumentOutOfRangeException(nameof(size));
        var count = checked(size.Width * size.Height);
        var bytes = (ulong)count * sizeof(uint);
        if (count > Array.MaxLength || bytes > device.Limits.MaxBufferBytes ||
            bytes > device.ShaderLimits.MaxStorageBufferBindingSize)
            throw new ArgumentOutOfRangeException(nameof(size));

        using var color = device.CreateTexture(new(size.Width, size.Height, 1, 1, Format.Rgba8Unorm,
            TextureUsage.Attachment | TextureUsage.Sampled));
        using var pixels = device.CreateBuffer(new(bytes, BufferUsage.Storage | BufferUsage.CopySrc));
        using var staging = device.CreateBuffer(new(bytes, BufferUsage.CopyDst | BufferUsage.Readback));
        using var sunset = device.CreateRenderPipeline(Shaders.Render, Format.Rgba8Unorm);
        using var pack = device.CreateComputePipeline(Shaders.Pack2D);
        var group = pack.Workgroup;
        var grid = new Grid(Jobs.Groups(size.Width, group.X), Jobs.Groups(size.Height, group.Y), 1);

        Ticket ready;
        using (var batch = device.Begin()) {
            var target = new RenderTarget(new(color.Id, new(Aspect.Color, 0, 1, 0, 1)),
                LoadOp.Clear, StoreOp.Store, Vector4.Zero);
            batch.Draw(target, sunset, new RenderArgs(size.Width, size.Height), new(3, 1, 0, 0));
            batch.Dispatch(pack, new Pack2DArgs(target.Color, pixels.Slice<uint>(),
                Width: size.Width, Height: size.Height), grid);
            batch.Copy(pixels.Slice<uint>(), staging.Slice<uint>());
            ready = batch.Submit([]);
        }

        var image = new uint[count];
        await device.ReadAsync(staging.Slice<uint>(), image, ready);
        return image;
    }
}
#endif
