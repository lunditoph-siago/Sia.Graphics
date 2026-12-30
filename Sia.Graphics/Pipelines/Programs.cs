using Sia.Shader.Layout;
using Sia.Shader.Artifacts;

namespace Sia.Graphics;

public readonly record struct ComputeProgram<TArgs>(ShaderSet Shader)
    where TArgs : struct, IBindings<BufferId, TextureId>;

public readonly record struct RenderProgram<TArgs>(ShaderSet Vertex, ShaderSet Fragment)
    where TArgs : struct, IBindings<BufferId, TextureId>;

public interface IPipelineDevice : IDevice
{
    public ShaderLimits ShaderLimits { get; }

    public IComputePipeline<TArgs> CreateComputePipeline<TArgs>(in ComputeProgram<TArgs> program)
        where TArgs : struct, IBindings<BufferId, TextureId>;

    public IRenderPipeline<TArgs> CreateRenderPipeline<TArgs>(
        in RenderProgram<TArgs> program,
        Format color)
        where TArgs : struct, IBindings<BufferId, TextureId>;
}
