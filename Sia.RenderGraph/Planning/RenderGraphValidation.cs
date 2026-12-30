using System.Numerics;

namespace Sia.RenderGraph;

[Flags]
public enum RenderGraphFormatAspects : byte
{
    None = 0,
    Color = 1,
    Depth = 2,
    Stencil = 4
}

public static class RenderGraphValidation
{
    private const RenderGraphBufferUsage k_AllBufferUsage =
        RenderGraphBufferUsage.MapRead |
        RenderGraphBufferUsage.MapWrite |
        RenderGraphBufferUsage.CopySource |
        RenderGraphBufferUsage.CopyDestination |
        RenderGraphBufferUsage.Index |
        RenderGraphBufferUsage.Vertex |
        RenderGraphBufferUsage.Uniform |
        RenderGraphBufferUsage.Storage |
        RenderGraphBufferUsage.Indirect |
        RenderGraphBufferUsage.QueryResolve;

    private const RenderGraphTextureUsage k_AllTextureUsage =
        RenderGraphTextureUsage.CopySource |
        RenderGraphTextureUsage.CopyDestination |
        RenderGraphTextureUsage.TextureBinding |
        RenderGraphTextureUsage.StorageBinding |
        RenderGraphTextureUsage.RenderAttachment |
        RenderGraphTextureUsage.TransientAttachment;

    public static void Validate(RenderGraphBufferDescriptor descriptor)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(descriptor.Name);
        if (descriptor.Size == 0) {
            throw new ArgumentOutOfRangeException(
                nameof(descriptor),
                "A render graph buffer must have a non-zero size.");
        }

        Validate(descriptor.Usage, nameof(descriptor));
    }

    public static void Validate(RenderGraphTextureDescriptor descriptor)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(descriptor.Name);
        if (descriptor.Format == RenderGraphTextureFormat.Undefined ||
            !Enum.IsDefined(descriptor.Format)) {
            throw new ArgumentOutOfRangeException(
                nameof(descriptor),
                "A render graph texture must have a defined format.");
        }
        if (descriptor.Width == 0 ||
            descriptor.Height == 0 ||
            descriptor.DepthOrArrayLayers == 0 ||
            descriptor.MipLevelCount == 0) {
            throw new ArgumentOutOfRangeException(
                nameof(descriptor),
                "Texture dimensions and mip level count must be non-zero.");
        }
        if (descriptor.SampleCount is not (1 or 4)) {
            throw new ArgumentOutOfRangeException(
                nameof(descriptor),
                "Texture sample count must be 1 or 4.");
        }
        if (descriptor.Dimension == RenderGraphTextureDimension.D1 &&
            (descriptor.Height != 1 ||
             descriptor.DepthOrArrayLayers != 1 ||
             descriptor.SampleCount != 1)) {
            throw new ArgumentException(
                "A 1D texture must have height, layer count, and sample count equal to 1.",
                nameof(descriptor));
        }
        if (descriptor.Dimension == RenderGraphTextureDimension.D3 &&
            descriptor.SampleCount != 1) {
            throw new ArgumentException(
                "A 3D texture cannot be multisampled.",
                nameof(descriptor));
        }
        if (descriptor.SampleCount > 1 &&
            (descriptor.Dimension != RenderGraphTextureDimension.D2 ||
             descriptor.DepthOrArrayLayers != 1 ||
             descriptor.MipLevelCount != 1)) {
            throw new ArgumentException(
                "A multisampled texture must be a single-layer 2D texture with one mip level.",
                nameof(descriptor));
        }

        var maximumMipLevelCount = GetMaximumMipLevelCount(descriptor);
        if (descriptor.MipLevelCount > maximumMipLevelCount) {
            throw new ArgumentOutOfRangeException(
                nameof(descriptor),
                $"Texture mip level count exceeds the maximum {maximumMipLevelCount}.");
        }

        Validate(descriptor.Usage, nameof(descriptor));
    }

    private static uint GetMaximumMipLevelCount(in RenderGraphTextureDescriptor descriptor)
    {
        var largestDimension = descriptor.Dimension switch {
            RenderGraphTextureDimension.D1 => descriptor.Width,
            RenderGraphTextureDimension.D2 => Math.Max(descriptor.Width, descriptor.Height),
            RenderGraphTextureDimension.D3 => Math.Max(
                Math.Max(descriptor.Width, descriptor.Height), descriptor.DepthOrArrayLayers),
            _ => throw new ArgumentOutOfRangeException(nameof(descriptor))
        };
        return (uint)BitOperations.Log2(largestDimension) + 1u;
    }

    public static void Validate(RenderGraphBufferUsage usage, string parameterName)
    {
        if ((usage & ~k_AllBufferUsage) != 0) {
            throw new ArgumentOutOfRangeException(
                parameterName,
                "Buffer usage contains unknown flags.");
        }
    }

    public static void Validate(RenderGraphTextureUsage usage, string parameterName)
    {
        if ((usage & ~k_AllTextureUsage) != 0) {
            throw new ArgumentOutOfRangeException(
                parameterName,
                "Texture usage contains unknown flags.");
        }
    }

    public static RenderGraphBufferRange Normalize(
        RenderGraphBufferDescriptor descriptor,
        RenderGraphBufferRange range)
    {
        if (range.Offset >= descriptor.Size) {
            throw new ArgumentOutOfRangeException(
                nameof(range),
                "Buffer range starts outside the buffer.");
        }

        var size = range.Size == 0
            ? descriptor.Size - range.Offset
            : range.Size;
        if (size > descriptor.Size - range.Offset) {
            throw new ArgumentOutOfRangeException(
                nameof(range),
                "Buffer range extends beyond the buffer.");
        }

        return new RenderGraphBufferRange(range.Offset, size);
    }

    public static RenderGraphTextureSubresourceRange Normalize(
        RenderGraphTextureDescriptor descriptor,
        RenderGraphTextureSubresourceRange subresources)
    {
        if (subresources.BaseMipLevel >= descriptor.MipLevelCount ||
            subresources.BaseArrayLayer >= descriptor.DepthOrArrayLayers) {
            throw new ArgumentOutOfRangeException(
                nameof(subresources),
                "Texture subresource range starts outside the texture.");
        }

        var mipLevelCount = subresources.MipLevelCount == 0
            ? descriptor.MipLevelCount - subresources.BaseMipLevel
            : subresources.MipLevelCount;
        var arrayLayerCount = subresources.ArrayLayerCount == 0
            ? descriptor.DepthOrArrayLayers - subresources.BaseArrayLayer
            : subresources.ArrayLayerCount;
        if (mipLevelCount > descriptor.MipLevelCount - subresources.BaseMipLevel ||
            arrayLayerCount > descriptor.DepthOrArrayLayers - subresources.BaseArrayLayer) {
            throw new ArgumentOutOfRangeException(
                nameof(subresources),
                "Texture subresource range extends beyond the texture.");
        }
        if (descriptor.Dimension == RenderGraphTextureDimension.D3 &&
            (subresources.BaseArrayLayer != 0 ||
             arrayLayerCount != descriptor.DepthOrArrayLayers)) {
            throw new ArgumentException(
                "3D texture accesses may select mip levels but not individual depth slices.",
                nameof(subresources));
        }

        var availableAspects = GetFormatAspects(descriptor.Format);
        var requestedAspects = GetRequestedAspects(
            availableAspects,
            subresources.Aspect);
        if (requestedAspects == RenderGraphFormatAspects.None) {
            throw new ArgumentException(
                "The selected aspect is not present in the texture format.",
                nameof(subresources));
        }

        return subresources with {
            MipLevelCount = mipLevelCount,
            ArrayLayerCount = arrayLayerCount
        };
    }

    public static void ValidateBufferAliases<TState, TId>(
        CompiledRenderGraph graph, TState state, Func<TState, RenderGraphBufferHandle, TId> identify)
        where TId : notnull
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(identify);
        Dictionary<RenderGraphBufferHandle, IEnumerable<RenderGraphBufferHandle>>? imports = null;
        ILookup<RenderGraphBufferHandle, RenderGraphBufferAccess>? uses = null;
        for (var i = 0; i < graph.Passes.Count; i++) {
            var accesses = graph.Passes[i].Buffers;
            for (var j = 0; j < accesses.Count; j++) {
                var write = accesses[j];
                if (write.Access == RenderGraphAccess.Read || !graph.IsImported(write.Buffer)) continue;
                imports ??= IndexImports(graph.Buffers.Where(static b => b.IsImported && b.Lifetime.IsUsed)
                    .Select(static b => b.Handle), state, identify);
                if (!imports.TryGetValue(write.Buffer, out var aliases)) continue;
                uses ??= graph.Passes.SelectMany(static p => p.Buffers).ToLookup(static u => u.Buffer);
                foreach (var alias in aliases) {
                    if (alias == write.Buffer) continue;
                    if (graph.IsExported(alias) || Overlaps(write.Range, uses[alias]))
                        throw new InvalidOperationException(
                            $"Conflicting buffer imports '{graph.GetName(write.Buffer)}' and '{graph.GetName(alias)}'.");
                }
            }
        }
    }

    public static void ValidateTextureAliases<TState, TId>(
        CompiledRenderGraph graph, TState state, Func<TState, RenderGraphTextureHandle, TId> identify)
        where TId : notnull
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(identify);
        Dictionary<RenderGraphTextureHandle, IEnumerable<RenderGraphTextureHandle>>? imports = null;
        ILookup<RenderGraphTextureHandle, RenderGraphTextureAccess>? uses = null;
        for (var i = 0; i < graph.Passes.Count; i++) {
            var accesses = graph.Passes[i].Textures;
            for (var j = 0; j < accesses.Count; j++) {
                var write = accesses[j];
                if (write.Access == RenderGraphAccess.Read || !graph.IsImported(write.Texture)) continue;
                imports ??= IndexImports(graph.Textures.Where(static t => t.IsImported && t.Lifetime.IsUsed)
                    .Select(static t => t.Handle), state, identify);
                if (!imports.TryGetValue(write.Texture, out var aliases)) continue;
                uses ??= graph.Passes.SelectMany(static p => p.Textures).ToLookup(static u => u.Texture);
                foreach (var alias in aliases) {
                    if (alias == write.Texture) continue;
                    var other = graph.GetTexture(alias);
                    if (other.IsExported || Overlaps(other.Descriptor.Format, write.Subresources, uses[alias]))
                        throw new InvalidOperationException(
                            $"Conflicting texture imports '{graph.GetName(write.Texture)}' and '{graph.GetName(alias)}'.");
                }
            }
        }
    }

    private static Dictionary<THandle, IEnumerable<THandle>> IndexImports<TState, THandle, TId>(
        IEnumerable<THandle> imports, TState state, Func<TState, THandle, TId> identify)
        where THandle : notnull
        where TId : notnull
    {
        var aliases = new Dictionary<THandle, IEnumerable<THandle>>();
        foreach (var group in imports.ToLookup(handle => identify(state, handle))) {
            var count = group.Count();
            if (count == 1) continue;
            aliases.EnsureCapacity(aliases.Count + count);
            foreach (var handle in group) aliases.Add(handle, group);
        }
        return aliases;
    }

    private static bool Overlaps(RenderGraphBufferRange range, IEnumerable<RenderGraphBufferAccess> uses)
    {
        foreach (var use in uses) {
            if (Overlaps(range, use.Range)) return true;
        }
        return false;
    }

    private static bool Overlaps(RenderGraphTextureFormat format, RenderGraphTextureSubresourceRange range,
        IEnumerable<RenderGraphTextureAccess> uses)
    {
        foreach (var use in uses) {
            if (Overlaps(format, range, use.Subresources)) return true;
        }
        return false;
    }

    public static bool Overlaps(
        RenderGraphBufferRange first,
        RenderGraphBufferRange second) =>
        Overlaps(first.Offset, first.Size, second.Offset, second.Size);

    private static bool Overlaps(ulong first, ulong size, ulong second, ulong count)
    {
        // Zero extends to the end. Compare distances to avoid overflowing the end offset.
        return first <= second ? size == 0 || second - first < size : count == 0 || first - second < count;
    }

    public static bool Overlaps(
        RenderGraphTextureFormat format,
        RenderGraphTextureSubresourceRange first,
        RenderGraphTextureSubresourceRange second)
    {
        var mipsOverlap = Overlaps(first.BaseMipLevel, first.MipLevelCount, second.BaseMipLevel, second.MipLevelCount);
        var layersOverlap = Overlaps(first.BaseArrayLayer, first.ArrayLayerCount, second.BaseArrayLayer, second.ArrayLayerCount);
        var availableAspects = GetFormatAspects(format);
        var aspectsOverlap =
            (GetRequestedAspects(availableAspects, first.Aspect) &
             GetRequestedAspects(availableAspects, second.Aspect)) != 0;
        return mipsOverlap && layersOverlap && aspectsOverlap;
    }

    public static RenderGraphFormatAspects GetFormatAspects(
        RenderGraphTextureFormat format) =>
        format switch {
            RenderGraphTextureFormat.Stencil8 => RenderGraphFormatAspects.Stencil,
            RenderGraphTextureFormat.Depth16Unorm or
            RenderGraphTextureFormat.Depth24Plus or
            RenderGraphTextureFormat.Depth32Float => RenderGraphFormatAspects.Depth,
            RenderGraphTextureFormat.Depth24PlusStencil8 or
            RenderGraphTextureFormat.Depth32FloatStencil8 =>
                RenderGraphFormatAspects.Depth | RenderGraphFormatAspects.Stencil,
            _ when format != RenderGraphTextureFormat.Undefined && Enum.IsDefined(format) => RenderGraphFormatAspects.Color,
            _ => throw new ArgumentOutOfRangeException(nameof(format))
        };

    public static RenderGraphFormatAspects GetRequestedAspects(
        RenderGraphFormatAspects available,
        RenderGraphTextureAspect aspect) =>
        aspect switch {
            RenderGraphTextureAspect.All => available,
            RenderGraphTextureAspect.DepthOnly =>
                available & RenderGraphFormatAspects.Depth,
            RenderGraphTextureAspect.StencilOnly =>
                available & RenderGraphFormatAspects.Stencil,
            _ => RenderGraphFormatAspects.None
        };
}
