using Sia.Reactive;
using Sia.RenderGraph;

namespace Sia.Graphics.Reactive;

public static partial class WgpuRenderGraphHooks
{
    public static void UseWgpuRenderGraphPassHandler(
        this ref Hooks hooks,
        WgpuRenderGraphRegistry registry,
        RenderGraphPassKey key,
        WgpuReactiveRenderGraphPassHandler handler)
    {
        hooks.UseRenderGraphRegistration(
            new PassHandlerDependencies(registry, key, handler),
            static (in PassHandlerDependencies dependencies) =>
                dependencies.Registry.BindPassHandler(
                    dependencies.Key,
                    dependencies.Handler));
    }

    private readonly record struct PassHandlerDependencies(
        WgpuRenderGraphRegistry Registry,
        RenderGraphPassKey Key,
        WgpuReactiveRenderGraphPassHandler Handler);
}
