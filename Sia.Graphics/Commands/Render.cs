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
    StoreOp Store,
    Vector4 ClearColor);

/// <summary>Vertex and instance indices in a portable shader include their respective first offsets.</summary>
public readonly record struct DrawRange(
    uint VertexCount,
    uint InstanceCount,
    uint FirstVertex,
    uint FirstInstance);

public interface IRenderBatch
{
    /// <summary>Apply Load once before the job and Store once after all its draws, including an empty job.</summary>
    public void Render<TJob>(in RenderTarget target, in TJob job)
        where TJob : struct, IRenderJob;
}

public interface IRenderJob
{
    public void Record<TCommands>(scoped ref TCommands commands)
        where TCommands : IRenderCommands, allows ref struct;
}

public interface IRenderCommands
{
    public void Draw<TArgs>(RenderPipeline<TArgs> pipeline, in TArgs args, DrawRange draw)
        where TArgs : struct, IBindings<BufferId, TextureId>;
}
