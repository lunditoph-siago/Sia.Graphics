using Sia.Shader.Layout;

namespace Sia.Graphics;

public readonly record struct PipelineId(DeviceId Device, int Slot, uint Generation);

public readonly record struct ComputePipeline<TArgs>(PipelineId Id, LayoutId Layout, WorkgroupSize Group)
    where TArgs : struct, IBindings<BufferId, TextureId>;

public readonly record struct RenderPipeline<TArgs>(PipelineId Id, LayoutId Layout, Format Color)
    where TArgs : struct, IBindings<BufferId, TextureId>;

public interface IPipelineOwner<TPipeline> : IDisposable where TPipeline : struct
{
    public TPipeline Pipeline { get; }
}
