using Sia.Reactive;
using Sia.RenderGraph;

namespace Sia.Graphics.Reactive;

public static class RenderGraphWorldExtensions
{
    public static RenderGraphRegistry ConfigureRenderGraph(this World world, IGraphicsDevice device)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(device);
        var registry = world.AcquireAddon<RenderGraphRegistry>();
        registry.Configure(device);
        world.AcquireAddon<Reconciler>();
        return registry;
    }

    public static CompiledRenderGraph PrepareRenderGraph(this World world)
    {
        world.FlushReactive();
        return world.GetAddon<RenderGraphRegistry>().PrepareGraph();
    }

    public static Ticket ExecuteRenderGraph(this World world, ReadOnlySpan<Ticket> waits = default)
    {
        world.FlushReactive();
        return world.GetAddon<RenderGraphRegistry>().Execute(waits);
    }

    public static Ticket ExecuteRenderGraph(this World world, RenderGraphTextureKey key,
        scoped in SurfaceFrame frame, ReadOnlySpan<Ticket> waits = default)
    {
        world.FlushReactive();
        return world.GetAddon<RenderGraphRegistry>().Execute(key, in frame, waits);
    }

    public static SystemChain AddRenderGraph(this SystemChain chain)
        => chain.Add<ReactiveRenderGraphSystem>();
}

public sealed class ReactiveRenderGraphSystem() : SystemBase(Matchers.Any)
{
    public override void Execute(WorldContext context, IEntityQuery query)
        => context.World.ExecuteRenderGraph();
}
