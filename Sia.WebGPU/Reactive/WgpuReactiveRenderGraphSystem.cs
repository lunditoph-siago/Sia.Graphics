using Sia;

namespace Sia.Graphics.Reactive;

public sealed class WgpuReactiveRenderGraphSystem() : SystemBase(Matchers.Any)
{
    public override void Execute(WorldContext context, IEntityQuery query)
    {
        if (!context.World.TryGetAddon<WgpuRenderGraphRegistry>(out _)) {
            throw new InvalidOperationException(
                "Configure the reactive render graph before scheduling its execution system.");
        }
        context.World.ExecuteWgpuRenderGraph();
    }
}
