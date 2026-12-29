using Sia.RenderGraph;

namespace Sia.WebGPU;

public static class WgpuRenderGraphLowerer
{
    public static WgpuRenderGraphPlan Lower(CompiledRenderGraph graph) =>
        Lower(graph, readbackExports: false);

    public static WgpuRenderGraphPlan Lower(CompiledRenderGraph graph, bool readbackExports)
    {
        ArgumentNullException.ThrowIfNull(graph);

        var buffers = graph.Buffers.Select(resource => {
            var usage = Lower(resource.Usage);
            if (readbackExports && resource.IsExported && !resource.IsImported)
                usage |= WGPUBufferUsage.CopySrc;
            var plan = new WgpuRenderGraphBufferPlan(resource, usage);
            plan.ValidateUsage();
            return plan;
        }).ToArray();
        var textures = graph.Textures.Select(resource => {
            var plan = new WgpuRenderGraphTexturePlan(
                resource,
                Lower(resource.Descriptor.Dimension),
                Lower(resource.Descriptor.Format),
                Lower(resource.Usage));
            plan.ValidateUsage();
            return plan;
        }).ToArray();

        return new WgpuRenderGraphPlan(graph, buffers, textures);
    }

    private static WGPUBufferUsage Lower(RenderGraphBufferUsage usage)
    {
        var result = WGPUBufferUsage.None;
        Add(usage, RenderGraphBufferUsage.MapRead, WGPUBufferUsage.MapRead, ref result);
        Add(usage, RenderGraphBufferUsage.MapWrite, WGPUBufferUsage.MapWrite, ref result);
        Add(usage, RenderGraphBufferUsage.CopySource, WGPUBufferUsage.CopySrc, ref result);
        Add(usage, RenderGraphBufferUsage.CopyDestination, WGPUBufferUsage.CopyDst, ref result);
        Add(usage, RenderGraphBufferUsage.Index, WGPUBufferUsage.Index, ref result);
        Add(usage, RenderGraphBufferUsage.Vertex, WGPUBufferUsage.Vertex, ref result);
        Add(usage, RenderGraphBufferUsage.Uniform, WGPUBufferUsage.Uniform, ref result);
        Add(usage, RenderGraphBufferUsage.Storage, WGPUBufferUsage.Storage, ref result);
        Add(usage, RenderGraphBufferUsage.Indirect, WGPUBufferUsage.Indirect, ref result);
        Add(usage, RenderGraphBufferUsage.QueryResolve, WGPUBufferUsage.QueryResolve, ref result);
        return result;
    }

    private static WGPUTextureUsage Lower(RenderGraphTextureUsage usage)
    {
        var result = WGPUTextureUsage.None;
        Add(usage, RenderGraphTextureUsage.CopySource, WGPUTextureUsage.CopySrc, ref result);
        Add(usage, RenderGraphTextureUsage.CopyDestination, WGPUTextureUsage.CopyDst, ref result);
        Add(usage, RenderGraphTextureUsage.TextureBinding, WGPUTextureUsage.TextureBinding, ref result);
        Add(usage, RenderGraphTextureUsage.StorageBinding, WGPUTextureUsage.StorageBinding, ref result);
        Add(usage, RenderGraphTextureUsage.RenderAttachment, WGPUTextureUsage.RenderAttachment, ref result);
        Add(usage, RenderGraphTextureUsage.TransientAttachment, WGPUTextureUsage.TransientAttachment, ref result);
        return result;
    }

    private static WGPUTextureDimension Lower(
        RenderGraphTextureDimension dimension) =>
        dimension switch {
            RenderGraphTextureDimension.D1 => WGPUTextureDimension._1D,
            RenderGraphTextureDimension.D2 => WGPUTextureDimension._2D,
            RenderGraphTextureDimension.D3 => WGPUTextureDimension._3D,
            _ => throw new ArgumentOutOfRangeException(nameof(dimension))
        };

    private static WGPUTextureFormat Lower(RenderGraphTextureFormat format)
    {
        if (format == RenderGraphTextureFormat.Undefined ||
            !Enum.IsDefined(format)) {
            throw new NotSupportedException(
                $"Texture format {format} cannot be lowered to WebGPU.");
        }

        return (WGPUTextureFormat)(int)format;
    }

    private static void Add(
        RenderGraphBufferUsage usage,
        RenderGraphBufferUsage flag,
        WGPUBufferUsage lowered,
        ref WGPUBufferUsage result)
    {
        if ((usage & flag) != 0) {
            result |= lowered;
        }
    }

    private static void Add(
        RenderGraphTextureUsage usage,
        RenderGraphTextureUsage flag,
        WGPUTextureUsage lowered,
        ref WGPUTextureUsage result)
    {
        if ((usage & flag) != 0) {
            result |= lowered;
        }
    }
}
