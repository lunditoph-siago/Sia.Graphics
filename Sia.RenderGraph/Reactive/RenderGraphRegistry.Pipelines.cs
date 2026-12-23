using Sia.RenderGraph;

namespace Sia.Graphics.Reactive;

public sealed partial class RenderGraphRegistry
{
    internal RenderGraphRegistration RegisterPipelinePass(RenderGraphPassKey key, RenderGraphPassKind kind,
        long order, RenderGraphPassDeclaration declare, Func<RenderGraphRegistry, RenderGraphPassHandler> prepare)
    {
        var pass = RegisterPass(key, key.Value, declare, kind, order);
        try {
            var binding = Bind(_handlers, key, prepare);
            return new(() => {
                binding.Dispose();
                pass.Dispose();
            });
        }
        catch {
            pass.Dispose();
            throw;
        }
    }

    internal ComputePipeline<TArgs> Acquire<TArgs>(ComputeProgram<TArgs> program)
        where TArgs : struct, IBindings<BufferId, TextureId>
        => Acquire(program, static (device, key) => device.CreateComputePipeline(key));

    internal RenderPipeline<TArgs> Acquire<TArgs>(RenderProgram<TArgs> program, RenderGraphTextureKey color)
        where TArgs : struct, IBindings<BufferId, TextureId>
        => Acquire((program, Texture(color).Desc.Format),
            static (device, key) => device.CreateRenderPipeline(key.program, new(key.Format)));

    private TPipeline Acquire<TKey, TPipeline>(TKey key, Func<IGraphicsDevice, TKey, IPipelineOwner<TPipeline>> create)
        where TKey : struct
        where TPipeline : struct
    {
        if (_pipelines.TryGetValue(key, out var cached)) return ((IPipelineOwner<TPipeline>)cached).Pipeline;
        var owner = create(Device, key);
        try {
            _pipelines.Add(key, owner);
            return owner.Pipeline;
        }
        catch {
            owner.Dispose();
            throw;
        }
    }
}
