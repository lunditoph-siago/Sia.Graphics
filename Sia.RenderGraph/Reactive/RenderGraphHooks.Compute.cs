using System.Runtime.CompilerServices;
using Sia.Reactive;
using Sia.RenderGraph;

namespace Sia.Graphics.Reactive;

public static partial class RenderGraphHooks
{
    [OverloadResolutionPriority(-1)]
    public static void UseComputePass<TArgs, TBindings>(
        this ref Hooks hooks,
        RenderGraphRegistry graph,
        RenderGraphPassKey key,
        in ComputeProgram<TArgs> program,
        in TBindings args,
        uint invocations,
        params ReadOnlySpan<RenderGraphBufferKey> fullyWritten)
        where TArgs : struct, IBindings<BufferId, TextureId>
        where TBindings : struct, IGraphBindings<TArgs>
        => RegisterComputePass(
            ref hooks,
            graph,
            key,
            in program,
            in args,
            invocations,
            groups: default,
            fullyWritten);

    public static void UseComputePass<TArgs, TBindings>(
        this ref Hooks hooks,
        RenderGraphRegistry graph,
        RenderGraphPassKey key,
        in ComputeProgram<TArgs> program,
        in TBindings args,
        Grid groups,
        params ReadOnlySpan<RenderGraphBufferKey> fullyWritten)
        where TArgs : struct, IBindings<BufferId, TextureId>
        where TBindings : struct, IGraphBindings<TArgs>
        => RegisterComputePass(
            ref hooks,
            graph,
            key,
            in program,
            in args,
            invocations: null,
            groups,
            fullyWritten);

    private static void RegisterComputePass<TArgs, TBindings>(
        ref Hooks hooks,
        RenderGraphRegistry graph,
        RenderGraphPassKey key,
        in ComputeProgram<TArgs> program,
        in TBindings args,
        uint? invocations,
        Grid groups,
        scoped ReadOnlySpan<RenderGraphBufferKey> fullyWritten)
        where TArgs : struct, IBindings<BufferId, TextureId>
        where TBindings : struct, IGraphBindings<TArgs>
    {
        var order = UsePipelineOrder(ref hooks, graph);
        var state = hooks.UseRef(static () => new PassState<DispatchState<TBindings>>()).Value;
        args.Declare(state.Begin());
        var outputs = state.Value.FullyWritten ?? [];
        if (!fullyWritten.SequenceEqual(outputs)) outputs = fullyWritten.ToArray();
        var layout = state.Update(new(args, invocations, groups, outputs));
        hooks.UseRenderGraphRegistration(
            new ComputePass<TArgs, TBindings>(
                graph,
                key,
                order,
                program,
                layout,
                state),
            static (in ComputePass<TArgs, TBindings> pass) => pass.Register());
    }

    private readonly record struct DispatchState<TBindings>(
        TBindings Args,
        uint? Invocations,
        Grid Groups,
        RenderGraphBufferKey[] FullyWritten);

    private readonly record struct ComputePass<TArgs, TBindings>(
        RenderGraphRegistry Graph,
        RenderGraphPassKey Key,
        long Order,
        ComputeProgram<TArgs> Program,
        RenderGraphPassDeclarationBuilder Layout,
        PassState<DispatchState<TBindings>> State)
        where TArgs : struct, IBindings<BufferId, TextureId>
        where TBindings : struct, IGraphBindings<TArgs>
    {
        public RenderGraphRegistration Register()
            => Graph.RegisterPipelinePass(
                Key,
                RenderGraphPassKind.Compute,
                Order,
                Layout.AppendTo,
                Prepare);

        private RenderGraphPassHandler Prepare(RenderGraphRegistry graph)
        {
            var pipeline = graph.Acquire(Order, Program);
            var state = State;
            return context => {
                var (args, invocations, groups, outputs) = state.Value;
                var resolved = args.Resolve(context);
                var grid = invocations is uint count ? pipeline.Workgroup.Groups(count) : groups;
                context.Dispatch(pipeline, resolved, grid, outputs);
            };
        }
    }
}
