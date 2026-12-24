using Sia.Reactive;
using Sia.RenderGraph;

namespace Sia.Graphics.Reactive;

public static partial class RenderGraphHooks
{
    public static void UseRenderGraphBuffer(
        this ref Hooks hooks,
        RenderGraphDeclarations registry,
        RenderGraphBufferKey key,
        in RenderGraphBufferDescriptor descriptor)
    {
        hooks.UseRenderGraphRegistration(
            new BufferDependencies(registry, key, descriptor),
            static (in BufferDependencies dependencies) =>
                dependencies.Registry.RegisterBuffer(
                    dependencies.Key,
                    dependencies.Descriptor));
    }

    public static void UseImportedRenderGraphBuffer(
        this ref Hooks hooks,
        RenderGraphDeclarations registry,
        RenderGraphBufferKey key,
        in RenderGraphBufferDescriptor descriptor)
    {
        hooks.UseRenderGraphRegistration(
            new BufferDependencies(registry, key, descriptor),
            static (in BufferDependencies dependencies) =>
                dependencies.Registry.RegisterImportedBuffer(
                    dependencies.Key,
                    dependencies.Descriptor));
    }

    public static void UseRenderGraphBufferExport(
        this ref Hooks hooks,
        RenderGraphDeclarations registry,
        RenderGraphBufferKey key,
        RenderGraphBufferUsage usage = RenderGraphBufferUsage.None)
    {
        hooks.UseRenderGraphRegistration(
            new BufferExportDependencies(registry, key, usage),
            static (in BufferExportDependencies dependencies) =>
                dependencies.Registry.RegisterBufferExport(
                    dependencies.Key,
                    dependencies.Usage));
    }

    public static void UseImportedRenderGraphBufferBinding(this ref Hooks hooks,
        RenderGraphRegistry registry, RenderGraphBufferKey key, IBufferOwner buffer)
        => hooks.UseRenderGraphRegistration((registry, key, buffer),
            static (in value) => value.registry.BindImportedBuffer(value.key, value.buffer));

    private readonly record struct BufferDependencies(
        RenderGraphDeclarations Registry,
        RenderGraphBufferKey Key,
        RenderGraphBufferDescriptor Descriptor);

    private readonly record struct BufferExportDependencies(
        RenderGraphDeclarations Registry,
        RenderGraphBufferKey Key,
        RenderGraphBufferUsage Usage);
}
