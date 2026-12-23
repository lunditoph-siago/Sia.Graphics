using Sia.Reactive;
using Sia.RenderGraph;
using Sia.WebGPU;

namespace Sia.Graphics.Reactive;

public static partial class WgpuRenderGraphHooks
{
    public static void UseImportedRenderGraphBufferBinding(
        this ref Hooks hooks,
        WgpuRenderGraphRegistry registry,
        RenderGraphBufferKey key,
        WgpuHandle<WGPUBuffer> buffer)
    {
        hooks.UseRenderGraphRegistration(
            new BufferBindingDependencies(registry, key, buffer),
            static (in BufferBindingDependencies dependencies) =>
                dependencies.Registry.BindImportedBuffer(
                    dependencies.Key,
                    dependencies.Buffer));
    }

    private readonly record struct BufferBindingDependencies(
        WgpuRenderGraphRegistry Registry,
        RenderGraphBufferKey Key,
        WgpuHandle<WGPUBuffer> Buffer);
}
