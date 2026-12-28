using Sia.Shader.Layout;

namespace Sia.Graphics;

public readonly record struct Grid(uint X, uint Y, uint Z);

public interface IComputeBatch
{
    public void Compute<TJob>(in TJob job) where TJob : struct, IComputeJob;
}

public interface IComputeJob
{
    public void Record<TCommands>(scoped ref TCommands commands)
        where TCommands : IComputeCommands, allows ref struct;
}

public interface IComputeCommands
{
    public void Dispatch<TArgs>(ComputePipeline<TArgs> pipeline, in TArgs args, Grid groups)
        where TArgs : struct, IBindings<BufferId, TextureId>;

    public void DispatchIndirect<TArgs>(ComputePipeline<TArgs> pipeline, in TArgs args, Slice<BufferId, uint> groups)
        where TArgs : struct, IBindings<BufferId, TextureId>
        => throw new NotSupportedException("Indirect compute dispatch is unavailable.");
}

public static class ComputeExtensions
{
    public static Grid Groups(this WorkgroupSize group, uint invocations)
    {
        if (group.X == 0 || group.Y != 1 || group.Z != 1)
            throw new ArgumentException("Expected a one-dimensional workgroup.", nameof(group));
        return new(invocations == 0 ? 0 : (invocations - 1) / group.X + 1, 1, 1);
    }

    [System.Runtime.CompilerServices.OverloadResolutionPriority(-1)]
    public static void Dispatch<TArgs>(this IComputeBatch batch, ComputePipeline<TArgs> pipeline,
        in TArgs args, uint invocations)
        where TArgs : struct, IBindings<BufferId, TextureId>
        => batch.Dispatch(pipeline, in args, pipeline.Group.Groups(invocations));

    public static void Dispatch<TArgs>(
        this IComputeBatch batch,
        ComputePipeline<TArgs> pipeline,
        in TArgs args,
        Grid groups)
        where TArgs : struct, IBindings<BufferId, TextureId>
        => batch.Compute(new DispatchJob<TArgs>(pipeline, args, groups));

    /// <summary>
    /// Read exactly three workgroup counts (X, Y, Z) at execution. The producer
    /// must keep each count within the device limits. A zero axis skips all work.
    /// The indirect buffer cannot also be bound as storage in this dispatch.
    /// </summary>
    public static void DispatchIndirect<TArgs>(this IComputeBatch batch, ComputePipeline<TArgs> pipeline,
        in TArgs args, Slice<BufferId, uint> groups)
        where TArgs : struct, IBindings<BufferId, TextureId>
        => batch.Compute(new IndirectJob<TArgs>(pipeline, args, groups));

    private readonly record struct IndirectJob<TArgs>(
        ComputePipeline<TArgs> Pipeline,
        TArgs Args,
        Slice<BufferId, uint> Groups) : IComputeJob
        where TArgs : struct, IBindings<BufferId, TextureId>
    {
        public void Record<TCommands>(scoped ref TCommands commands)
            where TCommands : IComputeCommands, allows ref struct
            => commands.DispatchIndirect(Pipeline, Args, Groups);
    }

    private readonly record struct DispatchJob<TArgs>(
        ComputePipeline<TArgs> Pipeline,
        TArgs Args,
        Grid Groups) : IComputeJob
        where TArgs : struct, IBindings<BufferId, TextureId>
    {
        public void Record<TCommands>(scoped ref TCommands commands)
            where TCommands : IComputeCommands, allows ref struct
            => commands.Dispatch(Pipeline, Args, Groups);
    }
}
