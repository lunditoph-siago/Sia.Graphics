namespace Sia.Graphics;

public static class RenderExtensions
{
    public static void Draw<TArgs>(this IRenderBatch batch, in RenderTarget target,
        RenderPipeline<TArgs> pipeline, in TArgs args, DrawRange draw)
        where TArgs : struct, IBindings<BufferId, TextureId>
        => batch.Render(target, new DrawJob<TArgs>(pipeline, args, draw));

    private readonly record struct DrawJob<TArgs>(RenderPipeline<TArgs> Pipeline, TArgs Args, DrawRange Draw) : IRenderJob
        where TArgs : struct, IBindings<BufferId, TextureId>
    {
        public void Record<TCommands>(scoped ref TCommands commands)
            where TCommands : IRenderCommands, allows ref struct
            => commands.Draw(Pipeline, Args, Draw);
    }
}
