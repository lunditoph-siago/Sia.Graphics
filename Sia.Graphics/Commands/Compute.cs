using Sia.Shader.Layout;

namespace Sia.Graphics;

public readonly record struct Grid(uint X, uint Y = 1, uint Z = 1);

public interface IComputeBatch
{
    public void Dispatch<TArgs>(
        IComputePipeline<TArgs> pipeline,
        TArgs args,
        Grid groups,
        IBindingValidation? expected = null)
        where TArgs : struct, IBindings<BufferId, TextureId>;

    public void DispatchIndirect<TArgs>(
        IComputePipeline<TArgs> pipeline,
        TArgs args,
        Slice<BufferId, uint> groups,
        IBindingValidation? expected = null)
        where TArgs : struct, IBindings<BufferId, TextureId>;

    public void Compute<TJob>(TJob job, IBindingValidation? expected = null)
        where TJob : struct, IComputeJob;
}

public interface IComputeJob
{
    public void Record<TCommands>(scoped ref TCommands commands)
        where TCommands : IComputeCommands, allows ref struct;
}

public interface IComputeCommands
{
    public void Dispatch<TArgs>(
        IComputePipeline<TArgs> pipeline,
        in TArgs args,
        Grid groups)
        where TArgs : struct, IBindings<BufferId, TextureId>;

    public void DispatchIndirect<TArgs>(
        IComputePipeline<TArgs> pipeline,
        in TArgs args,
        Slice<BufferId, uint> groups)
        where TArgs : struct, IBindings<BufferId, TextureId>;
}

public static class ComputeExtensions
{
    public static Grid Groups(this WorkgroupSize group, uint invocations)
    {
        if (group.X == 0 || group.Y != 1 || group.Z != 1)
            throw new ArgumentException("Expected a one-dimensional workgroup.", nameof(group));
        return new(Jobs.Groups(invocations, group.X));
    }

    public static void DispatchThreads<TArgs>(
        this IComputeBatch batch,
        IComputePipeline<TArgs> pipeline,
        TArgs args,
        uint threads,
        IBindingValidation? expected = null)
        where TArgs : struct, IBindings<BufferId, TextureId>
        => batch.Dispatch(pipeline, args, pipeline.Workgroup.Groups(threads), expected);
}
