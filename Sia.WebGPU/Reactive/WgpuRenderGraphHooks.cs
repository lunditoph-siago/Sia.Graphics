using Sia.Reactive;
using Sia.WebGPU;

namespace Sia.Graphics.Reactive;

public static class WgpuRenderGraphHooks
{
    public static void UseImportedRenderGraphBufferBinding(this ref Hooks hooks,
        WgpuRenderGraphRegistry registry, RenderGraphBufferKey key, WgpuHandle<WGPUBuffer> buffer)
        => hooks.UseRenderGraphRegistration((registry, key, buffer),
            static (in value) => value.registry.BindImportedBuffer(value.key, value.buffer));

    public static void UseImportedRenderGraphTextureBinding(this ref Hooks hooks,
        WgpuRenderGraphRegistry registry, RenderGraphTextureKey key, WgpuHandle<WGPUTexture> texture)
        => hooks.UseRenderGraphRegistration((registry, key, texture),
            static (in value) => value.registry.BindImportedTexture(value.key, value.texture));

    public static void UseWgpuRenderGraphPassHandler(this ref Hooks hooks,
        WgpuRenderGraphRegistry registry, RenderGraphPassKey key, WgpuReactiveRenderGraphPassHandler handler)
        => hooks.UseRenderGraphRegistration((registry, key, handler),
            static (in value) => value.registry.BindPassHandler(value.key, value.handler));
}
