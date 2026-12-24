using Sia.Shader.Layout;
using Sia.Shader.Artifacts;

namespace Sia.Graphics;

public readonly record struct ComputeProgram<TArgs>(ShaderSet Shader)
    where TArgs : struct, IBindings<BufferId, TextureId>;

public readonly record struct RenderProgram<TArgs>(ShaderSet Vertex, ShaderSet Fragment)
    where TArgs : struct, IBindings<BufferId, TextureId>;

public readonly record struct RenderPipelineDesc(Format Color);

public interface IPipelineDevice : IDevice
{
    public ShaderLimits ShaderLimits { get; }

    public IPipelineOwner<ComputePipeline<TArgs>> CreateComputePipeline<TArgs>(in ComputeProgram<TArgs> program)
        where TArgs : struct, IBindings<BufferId, TextureId>;

    public IPipelineOwner<RenderPipeline<TArgs>> CreateRenderPipeline<TArgs>(in RenderProgram<TArgs> program,
        in RenderPipelineDesc desc)
        where TArgs : struct, IBindings<BufferId, TextureId>;
}
