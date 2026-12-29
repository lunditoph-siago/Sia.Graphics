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
        using var sunset = device.CreateRenderPipeline(Shaders.Render, new(Format.Rgba8Unorm));
        using var pack = device.CreateComputePipeline(Shaders.Pack2D);
        var group = pack.Pipeline.Group;
        var grid = new Grid(Jobs.Groups(size.Width, group.X), Jobs.Groups(size.Height, group.Y), 1);

        Ticket ready;
        using (var batch = device.Queue.Begin()) {
            if (!batch.TryRender(out var render) || !batch.TryCompute(out var compute) || !batch.TryCopy(out var copy))
                throw new NotSupportedException("The scene requires render, compute and copy commands.");

            var target = new RenderTarget(new(color.Id, new(Aspect.Color, 0, 1, 0, 1)),
                LoadOp.Clear, StoreOp.Store, Vector4.Zero);
            render.Draw(target, sunset.Pipeline, new RenderArgs(size.Width, size.Height), new(3, 1, 0, 0));
            compute.Dispatch(pack.Pipeline, new Pack2DArgs(target.Color, pixels.Slice<uint>(),
                Width: size.Width, Height: size.Height), grid);
            copy.Copy(pixels.Slice<uint>(), staging.Slice<uint>());
            ready = batch.Submit([]);
        }

        var image = new uint[count];
        await device.ReadAsync(staging.Slice<uint>(), image, ready);
        return image;
    }
}
#endif
