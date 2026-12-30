using System.Numerics;

namespace Sia.Graphics;

public enum LoadOp
{
    Clear,
    Load
}

public enum StoreOp
{
    Store,
    Discard
}

public readonly record struct RenderTarget(
    TextureView<TextureId> Color,
    LoadOp Load,
    StoreOp Store = StoreOp.Store,
    Vector4 ClearColor = default);

public readonly record struct DrawRange(
    uint VertexCount,
    uint InstanceCount = 1,
    uint FirstVertex = 0,
    uint FirstInstance = 0);

public interface IRenderBatch
{
    public void Render<TJob>(
        in RenderTarget target,
        in TJob job,
        IBindingValidation? expected = null)
        where TJob : struct, IRenderJob;
}

public interface IRenderJob
{
    public void Record<TCommands>(scoped ref TCommands commands)
        where TCommands : IRenderCommands, allows ref struct;
}

public interface IRenderCommands
{
    public void Draw<TArgs>(IRenderPipeline<TArgs> pipeline, in TArgs args, DrawRange draw)
        where TArgs : struct, IBindings<BufferId, TextureId>;
}
