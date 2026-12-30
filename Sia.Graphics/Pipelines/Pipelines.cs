using Sia.Shader.Layout;

namespace Sia.Graphics;

public interface IComputePipeline<TArgs> : IDisposable
    where TArgs : struct, IBindings<BufferId, TextureId>
{
    public WorkgroupSize Workgroup { get; }
}

public interface IRenderPipeline<TArgs> : IDisposable
    where TArgs : struct, IBindings<BufferId, TextureId>
{
    public Format Color { get; }
}
