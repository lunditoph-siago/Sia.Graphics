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

    public static void UseImportedRenderGraphBufferBinding(
        this ref Hooks hooks,
        RenderGraphRegistry registry,
        RenderGraphBufferKey key,
        IBufferOwner buffer)
    {
        hooks.UseRenderGraphRegistration(
            new BufferBindingDependencies(registry, key, buffer),
            static (in BufferBindingDependencies dependencies) =>
                dependencies.Registry.BindImportedBuffer(
                    dependencies.Key,
                    dependencies.Buffer));
    }

    private readonly record struct BufferDependencies(
        RenderGraphDeclarations Registry,
        RenderGraphBufferKey Key,
        RenderGraphBufferDescriptor Descriptor);

    private readonly record struct BufferExportDependencies(
        RenderGraphDeclarations Registry,
        RenderGraphBufferKey Key,
        RenderGraphBufferUsage Usage);

    private readonly record struct BufferBindingDependencies(
        RenderGraphRegistry Registry,
        RenderGraphBufferKey Key,
        IBufferOwner Buffer);
}
