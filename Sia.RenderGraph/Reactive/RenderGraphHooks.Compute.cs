using Sia.Reactive;
using Sia.RenderGraph;

namespace Sia.Graphics.Reactive;

public static partial class RenderGraphHooks
{
    public static void UseComputePass<TArgs, TBindings>(this ref Hooks hooks,
        RenderGraphRegistry graph, RenderGraphPassKey key, in ComputeProgram<TArgs> program,
        in TBindings args, uint invocations)
        where TArgs : struct, IBindings<BufferId, TextureId>
        where TBindings : struct, IGraphBindings<TArgs>, IEquatable<TBindings>
    {
        var order = UsePipelineOrder(ref hooks, graph);
        hooks.UseRenderGraphRegistration(new ComputePass<TArgs, TBindings>(graph, key, order, program, args, invocations),
            static (in ComputePass<TArgs, TBindings> pass) => pass.Register());
    }

    private readonly record struct ComputePass<TArgs, TBindings>(RenderGraphRegistry Graph,
        RenderGraphPassKey Key, long Order, ComputeProgram<TArgs> Program, TBindings Args, uint Invocations)
        where TArgs : struct, IBindings<BufferId, TextureId>
        where TBindings : struct, IGraphBindings<TArgs>
    {
        public RenderGraphRegistration Register()
            => Graph.RegisterPipelinePass(Key, RenderGraphPassKind.Compute, Order, Args.Declare, Prepare);

        private RenderGraphPassHandler Prepare(RenderGraphRegistry graph)
        {
            var pipeline = graph.Acquire(Order, Program);
            var groups = pipeline.Group.Groups(Invocations);
            var args = Args;
            return context => context.Dispatch(pipeline, args.Resolve(context), groups);
        }
    }
}
