using System.Numerics;
using Sia.Reactive;
using Sia.RenderGraph;

namespace Sia.Graphics.Reactive;

public static partial class RenderGraphHooks
{
    public static void UseRenderPass<TArgs, TBindings>(this ref Hooks hooks,
        RenderGraphRegistry graph, RenderGraphPassKey key, in RenderProgram<TArgs> program,
        in TBindings args, RenderGraphTextureKey color, DrawRange draw, LoadOp load = LoadOp.Clear,
        StoreOp store = StoreOp.Store, Vector4 clearColor = default)
        where TArgs : struct, IBindings<BufferId, TextureId>
        where TBindings : struct, IGraphBindings<TArgs>, IEquatable<TBindings>
    {
        var order = UsePipelineOrder(ref hooks, graph);
        hooks.UseRenderGraphRegistration(new RenderPass<TArgs, TBindings>(
            graph, key, order, program, args, color, draw, load, store, clearColor),
            static (in RenderPass<TArgs, TBindings> pass) => pass.Register());
    }

    private readonly record struct RenderPass<TArgs, TBindings>(RenderGraphRegistry Graph, RenderGraphPassKey Key,
        long Order, RenderProgram<TArgs> Program, TBindings Args, RenderGraphTextureKey Color, DrawRange Draw,
        LoadOp Load, StoreOp Store, Vector4 ClearColor)
        where TArgs : struct, IBindings<BufferId, TextureId>
        where TBindings : struct, IGraphBindings<TArgs>
    {
        public RenderGraphRegistration Register()
            => Graph.RegisterPipelinePass(Key, RenderGraphPassKind.Render, Order, Declare, Prepare);

        private void Declare(RenderGraphPassDeclarationBuilder pass)
        {
            Args.Declare(pass);
            var range = new RenderGraphTextureSubresourceRange(0, 1, 0, 1);
            if (Load == LoadOp.Load)
                pass.ReadWrite(Color, RenderGraphTextureUsage.RenderAttachment, range);
            else
                pass.Write(Color, RenderGraphTextureUsage.RenderAttachment, range);
        }

        private RenderGraphPassHandler Prepare(RenderGraphRegistry graph)
        {
            var pipeline = graph.Acquire(Order, Program, Color);
            var pass = this;
            return context => {
                var target = new RenderTarget(context.GetTexture(pass.Color), pass.Load, pass.Store, pass.ClearColor);
                context.Draw(target, pipeline, pass.Args.Resolve(context), pass.Draw);
            };
        }
    }
}
