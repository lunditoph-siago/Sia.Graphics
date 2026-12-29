using Sia.RenderGraph;

namespace Sia.WebGPU;

public static class WgpuRenderGraphLowerer
{
    public static WgpuRenderGraphPlan Lower(CompiledRenderGraph graph) =>
        Lower(graph, readbackExports: false);

    public static WgpuRenderGraphPlan Lower(CompiledRenderGraph graph, bool readbackExports)
    {
        ArgumentNullException.ThrowIfNull(graph);

        // Validated buffer and texture usage flags match the bit positions in webgpu.h.
        var buffers = graph.Buffers.Select(resource => {
            var usage = (WGPUBufferUsage)resource.Usage;
            if (readbackExports && resource.IsExported && !resource.IsImported)
                usage |= WGPUBufferUsage.CopySrc;
            var plan = new WgpuRenderGraphBufferPlan(resource, usage);
            plan.ValidateUsage();
            return plan;
        }).ToArray();

        var textures = graph.Textures.Select(static resource => {
            var plan = new WgpuRenderGraphTexturePlan(
                resource,
                LowerDimension(resource.Descriptor.Dimension),
                LowerFormat(resource.Descriptor.Format),
                (WGPUTextureUsage)resource.Usage);
            plan.ValidateUsage();
            return plan;
        }).ToArray();

        return new WgpuRenderGraphPlan(graph, buffers, textures);
    }

    private static WGPUTextureDimension LowerDimension(RenderGraphTextureDimension dimension) =>
        dimension switch {
            RenderGraphTextureDimension.D1 => WGPUTextureDimension._1D,
            RenderGraphTextureDimension.D2 => WGPUTextureDimension._2D,
            RenderGraphTextureDimension.D3 => WGPUTextureDimension._3D,
            _ => throw new ArgumentOutOfRangeException(nameof(dimension))
        };

    private static WGPUTextureFormat LowerFormat(RenderGraphTextureFormat format)
    {
        if (format == RenderGraphTextureFormat.Undefined || !Enum.IsDefined(format))
            throw new NotSupportedException($"Texture format {format} cannot be lowered to WebGPU.");
        return (WGPUTextureFormat)format;
    }
}
