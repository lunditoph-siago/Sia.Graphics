using Sia.Reactive;
using Sia.RenderGraph;

namespace Sia.Graphics.Reactive;

public static partial class RenderGraphHooks
{
    public static void UseComputePass<TArgs, TBindings>(this ref Hooks hooks,
        RenderGraphRegistry graph, RenderGraphPassKey key, in ComputeProgram<TArgs> program,
        in TBindings args, uint invocations)
        where TArgs : struct, IBindings<BufferId, TextureId>
        where TBindings : struct, IGraphBindings<TArgs>
    {
        var order = UsePipelineOrder(ref hooks, graph);
        var state = hooks.UseRef(static () => new PassState<(TBindings Args, uint Invocations)>()).Value;
        args.Declare(state.Begin());
        var layout = state.Update((args, invocations));
        hooks.UseRenderGraphRegistration(new ComputePass<TArgs, TBindings>(graph, key, order, program, layout, state),
            static (in ComputePass<TArgs, TBindings> pass) => pass.Register());
    }

    private readonly record struct ComputePass<TArgs, TBindings>(RenderGraphRegistry Graph,
        RenderGraphPassKey Key, long Order, ComputeProgram<TArgs> Program,
        RenderGraphPassDeclarationBuilder Layout, PassState<(TBindings Args, uint Invocations)> State)
        where TArgs : struct, IBindings<BufferId, TextureId>
        where TBindings : struct, IGraphBindings<TArgs>
    {
        public RenderGraphRegistration Register()
            => Graph.RegisterPipelinePass(Key, RenderGraphPassKind.Compute, Order, Layout.AppendTo, Prepare);

        private RenderGraphPassHandler Prepare(RenderGraphRegistry graph)
        {
            var pipeline = graph.Acquire(Order, Program);
            var state = State;
            return context => {
                var (args, invocations) = state.Value;
                context.Dispatch(pipeline, args.Resolve(context), pipeline.Group.Groups(invocations));
            };
        }
    }
}
