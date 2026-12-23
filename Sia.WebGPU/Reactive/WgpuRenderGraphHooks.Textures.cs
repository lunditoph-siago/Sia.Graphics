using Sia.Reactive;
using Sia.RenderGraph;
using Sia.WebGPU;

namespace Sia.Graphics.Reactive;

public static partial class WgpuRenderGraphHooks
{
    public static void UseImportedRenderGraphTextureBinding(
        this ref Hooks hooks,
        WgpuRenderGraphRegistry registry,
        RenderGraphTextureKey key,
        WgpuHandle<WGPUTexture> texture)
    {
        hooks.UseRenderGraphRegistration(
            new TextureBindingDependencies(registry, key, texture),
            static (in TextureBindingDependencies dependencies) =>
                dependencies.Registry.BindImportedTexture(
                    dependencies.Key,
                    dependencies.Texture));
    }

    private readonly record struct TextureBindingDependencies(
        WgpuRenderGraphRegistry Registry,
        RenderGraphTextureKey Key,
        WgpuHandle<WGPUTexture> Texture);
}
