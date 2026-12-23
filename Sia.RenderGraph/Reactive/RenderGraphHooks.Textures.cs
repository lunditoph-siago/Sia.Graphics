using Sia.Reactive;
using Sia.RenderGraph;

namespace Sia.Graphics.Reactive;

public static partial class RenderGraphHooks
{
    public static void UseRenderGraphTexture(
        this ref Hooks hooks,
        RenderGraphDeclarations registry,
        RenderGraphTextureKey key,
        in RenderGraphTextureDescriptor descriptor)
    {
        hooks.UseRenderGraphRegistration(
            new TextureDependencies(registry, key, descriptor),
            static (in TextureDependencies dependencies) =>
                dependencies.Registry.RegisterTexture(
                    dependencies.Key,
                    dependencies.Descriptor));
    }

    public static void UseImportedRenderGraphTexture(
        this ref Hooks hooks,
        RenderGraphDeclarations registry,
        RenderGraphTextureKey key,
        in RenderGraphTextureDescriptor descriptor)
    {
        hooks.UseRenderGraphRegistration(
            new TextureDependencies(registry, key, descriptor),
            static (in TextureDependencies dependencies) =>
                dependencies.Registry.RegisterImportedTexture(
                    dependencies.Key,
                    dependencies.Descriptor));
    }

    public static void UseRenderGraphTextureExport(
        this ref Hooks hooks,
        RenderGraphDeclarations registry,
        RenderGraphTextureKey key,
        RenderGraphTextureUsage usage = RenderGraphTextureUsage.None)
    {
        hooks.UseRenderGraphRegistration(
            new TextureExportDependencies(registry, key, usage),
            static (in TextureExportDependencies dependencies) =>
                dependencies.Registry.RegisterTextureExport(
                    dependencies.Key,
                    dependencies.Usage));
    }

    public static void UseImportedRenderGraphTextureBinding(
        this ref Hooks hooks,
        RenderGraphRegistry registry,
        RenderGraphTextureKey key,
        ITextureOwner texture)
    {
        hooks.UseRenderGraphRegistration(
            new TextureBindingDependencies(registry, key, texture),
            static (in TextureBindingDependencies dependencies) =>
                dependencies.Registry.BindImportedTexture(
                    dependencies.Key,
                    dependencies.Texture));
    }

    private readonly record struct TextureDependencies(
        RenderGraphDeclarations Registry,
        RenderGraphTextureKey Key,
        RenderGraphTextureDescriptor Descriptor);

    private readonly record struct TextureExportDependencies(
        RenderGraphDeclarations Registry,
        RenderGraphTextureKey Key,
        RenderGraphTextureUsage Usage);

    private readonly record struct TextureBindingDependencies(
        RenderGraphRegistry Registry,
        RenderGraphTextureKey Key,
        ITextureOwner Texture);
}
