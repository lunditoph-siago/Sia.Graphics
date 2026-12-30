namespace Sia.Graphics;

public static class RenderExtensions
{
    public static void Draw<TArgs>(
        this IRenderBatch batch,
        in RenderTarget target,
        IRenderPipeline<TArgs> pipeline,
        in TArgs args,
        DrawRange draw,
        IBindingValidation? expected = null)
        where TArgs : struct, IBindings<BufferId, TextureId>
        => batch.Render(target, new DrawJob<TArgs>(pipeline, args, draw), expected);

    private readonly struct DrawJob<TArgs>(
        IRenderPipeline<TArgs> pipeline,
        TArgs args,
        DrawRange draw) : IRenderJob
        where TArgs : struct, IBindings<BufferId, TextureId>
    {
        public void Record<TCommands>(scoped ref TCommands commands)
            where TCommands : IRenderCommands, allows ref struct
            => commands.Draw(pipeline, in args, draw);
    }
}
