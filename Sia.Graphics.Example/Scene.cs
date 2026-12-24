using Sia.Graphics.Reactive;
using Sia.Reactive;
using Sia.RenderGraph;

namespace Sia.Graphics.Example;

internal sealed partial class Scene : IDisposable
{
    private static readonly RenderGraphTextureKey s_Surface = new("surface");
    private readonly ISwapChain _chain;
    private readonly IPipelineOwner<RenderPipeline<RenderArgs>>? _pipeline;
    private readonly World? _world;
    private ReactiveMount<TextureDesc>? _mount;

    public Scene(ISwapChain chain, bool reactive)
    {
        _chain = chain;
        if (reactive) {
            _world = new World();
            _world.ConfigureRenderGraph(chain.Device);
        }
        else {
            _pipeline = chain.Device.CreateRenderPipeline(Shaders.Render, new(chain.Format));
        }
    }

    public FrameStatus Draw(PixelSize size)
        => _pipeline is { } pipeline
            ? _chain.Draw(size, pipeline.Pipeline, static pixels => new RenderArgs(pixels.Width, pixels.Height), new(3, 1, 0, 0))
            : _chain.RenderFrame(size, this, SubmitGraph);

    private static Ticket SubmitGraph(Scene scene, scoped in SurfaceFrame frame)
    {
        var world = scene._world!;
        var desc = frame.Desc;
        if (scene._mount is not { } mount)
            scene._mount = world.Mount(Declare, desc);
        else if (mount.Props != desc)
            mount.Update(desc);

        return world.ExecuteRenderGraph(s_Surface, in frame);
    }

    private static ReactiveNode Declare(in TextureDesc target, ref Hooks hooks)
    {
        var graph = hooks.UseRenderGraph();
        hooks.UseSurfaceTexture(graph, s_Surface, target);
        hooks.UseRenderPass(graph, new("sunset"), Shaders.Render,
            new RenderGraphArgs(target.Width, target.Height), s_Surface, new(3, 1, 0, 0));
        return Sia.Reactive.Reactive.None;
    }

    public void Dispose()
    {
        _world?.Dispose();
        _pipeline?.Dispose();
    }
}
