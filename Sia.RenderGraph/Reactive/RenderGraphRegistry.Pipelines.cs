using Sia.RenderGraph;

namespace Sia.Graphics.Reactive;

public sealed partial class RenderGraphRegistry
{
    private readonly Dictionary<object, Pipeline> _pipelines = [];
    private readonly Dictionary<long, Pipeline> _passPipelines = [];

    internal void CheckPassUpdate() => CheckMutable();

    private sealed class Pipeline(object key, IDisposable owner)
    {
        public object Key => key;
        public IDisposable Owner => owner;
        public int Users { get; set; }
    }

    internal RenderGraphRegistration RegisterPipelinePass(RenderGraphPassKey key, RenderGraphPassKind kind,
        long order, RenderGraphPassDeclaration declare, Func<RenderGraphRegistry, RenderGraphPassHandler> prepare)
    {
        var pass = RegisterPass(key, key.Value, declare, kind, order);
        try {
            var binding = Bind(_handlers, key, prepare);
            return new(() => {
                pass.Dispose();
                binding.Dispose();
            });
        }
        catch {
            pass.Dispose();
            throw;
        }
    }

    internal IComputePipeline<TArgs> Acquire<TArgs>(long order, ComputeProgram<TArgs> program)
        where TArgs : struct, IBindings<BufferId, TextureId>
        => Acquire(order, program, static (device, key) => device.CreateComputePipeline(key));

    internal IRenderPipeline<TArgs> Acquire<TArgs>(
        long order,
        RenderProgram<TArgs> program,
        RenderGraphTextureKey color)
        where TArgs : struct, IBindings<BufferId, TextureId>
        => Acquire(order, (program, Texture(color).Desc.Format),
            static (device, key) => device.CreateRenderPipeline(key.program, key.Format));

    private TPipeline Acquire<TKey, TPipeline>(
        long order,
        TKey key,
        Func<IGraphicsDevice, TKey, TPipeline> create)
        where TKey : struct
        where TPipeline : class, IDisposable
    {
        object identity = key;
        if (!_pipelines.TryGetValue(identity, out var pipeline)) {
            var owner = create(Device, key);
            try {
                pipeline = new(identity, owner);
                _pipelines.Add(identity, pipeline);
            }
            catch {
                owner.Dispose();
                throw;
            }
        }
        _passPipelines.Add(order, pipeline);
        pipeline.Users++;
        return (TPipeline)pipeline.Owner;
    }

    internal void ReleasePipeline(long order)
    {
        if (_passPipelines.Count == 0) return;
        CheckMutable();
        if (!_passPipelines.TryGetValue(order, out var pipeline)) return;
        if (pipeline.Users == 1) {
            pipeline.Owner.Dispose();
            _pipelines.Remove(pipeline.Key);
        }
        pipeline.Users--;
        _passPipelines.Remove(order);
    }
}
