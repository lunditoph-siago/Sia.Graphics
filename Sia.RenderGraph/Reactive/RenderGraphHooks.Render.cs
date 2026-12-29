using System.Numerics;
using Sia.Reactive;
using Sia.RenderGraph;

namespace Sia.Graphics.Reactive;

public static partial class RenderGraphHooks
{
    /// <summary>
    /// Schedule a draw to the color attachment. Initialize graph-owned storage outputs with
    /// a copy or a compute pass declaring fullyWritten before relying on their contents.
    /// </summary>
    public static void UseRenderPass<TArgs, TBindings>(this ref Hooks hooks,
        RenderGraphRegistry graph, RenderGraphPassKey key, in RenderProgram<TArgs> program,
        in TBindings args, RenderGraphTextureKey color, DrawRange draw, LoadOp load = LoadOp.Clear,
        StoreOp store = StoreOp.Store, Vector4 clearColor = default)
        where TArgs : struct, IBindings<BufferId, TextureId>
        where TBindings : struct, IGraphBindings<TArgs>
    {
        var order = UsePipelineOrder(ref hooks, graph);
        var state = hooks.UseRef(static () => new PassState<(TBindings Args, DrawRange Draw, Vector4 ClearColor)>()).Value;
        args.Declare(state.Begin());
        var layout = state.Update((args, draw, clearColor));
        hooks.UseRenderGraphRegistration(new RenderPass<TArgs, TBindings>(
            graph, key, order, program, color, load, store, layout, state),
            static (in RenderPass<TArgs, TBindings> pass) => pass.Register());
    }

    private readonly record struct RenderPass<TArgs, TBindings>(RenderGraphRegistry Graph, RenderGraphPassKey Key,
        long Order, RenderProgram<TArgs> Program, RenderGraphTextureKey Color, LoadOp Load, StoreOp Store,
        RenderGraphPassDeclarationBuilder Layout, PassState<(TBindings Args, DrawRange Draw, Vector4 ClearColor)> State)
        where TArgs : struct, IBindings<BufferId, TextureId>
        where TBindings : struct, IGraphBindings<TArgs>
    {
        public RenderGraphRegistration Register()
            => Graph.RegisterPipelinePass(Key, RenderGraphPassKind.Render, Order, Declare, Prepare);

        private void Declare(RenderGraphPassDeclarationBuilder pass)
        {
            Layout.AppendTo(pass);
            var range = new RenderGraphTextureSubresourceRange(0, 1, 0, 1);
            if (Load == LoadOp.Load)
                pass.ReadWrite(Color, RenderGraphTextureUsage.RenderAttachment, range, Store);
            else
                pass.Write(Color, RenderGraphTextureUsage.RenderAttachment, range, Store);
        }

        private RenderGraphPassHandler Prepare(RenderGraphRegistry graph)
        {
            var pipeline = graph.Acquire(Order, Program, Color);
            var pass = this;
            return context => {
                var (args, draw, clearColor) = pass.State.Value;
                var target = new RenderTarget(context.GetTexture(pass.Color), pass.Load, pass.Store, clearColor);
                context.Draw(target, pipeline, args.Resolve(context), draw);
            };
        }
    }
}
