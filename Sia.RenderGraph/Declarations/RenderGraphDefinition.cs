using Sia.Graphics;

namespace Sia.RenderGraph;

public sealed class RenderGraphDefinition
{
    private readonly RenderGraphBufferDefinition[] _buffers;
    private readonly RenderGraphTextureDefinition[] _textures;

    internal RenderGraphDefinition(
        int graphId,
        RenderGraphBufferDefinition[] buffers,
        RenderGraphTextureDefinition[] textures,
        RenderGraphPassDefinition[] passes)
    {
        GraphId = graphId;
        PassGraphId = graphId;
        _buffers = buffers;
        _textures = textures;
        Passes = passes;
    }

    public int BufferCount => Buffers.Length;

    public int TextureCount => Textures.Length;

    public int ResourceCount => BufferCount + TextureCount;

    public int PassCount => Passes.Length;

    public int GraphId { get; }
    public int PassGraphId { get; internal init; }

    public ReadOnlySpan<RenderGraphBufferDefinition> Buffers => _buffers;

    public ReadOnlySpan<RenderGraphTextureDefinition> Textures => _textures;

    internal RenderGraphPassDefinition[] Passes { get; }

    public RenderGraphPassHandle GetPassHandle(int index)
    {
        if ((uint)index >= (uint)PassCount)
            throw new ArgumentOutOfRangeException(nameof(index));
        return new(PassGraphId, index);
    }

    public ReadOnlySpan<RenderGraphBufferUse> GetBufferUses(RenderGraphPassHandle pass) => GetPass(pass).Buffers;

    public ReadOnlySpan<RenderGraphTextureUse> GetTextureUses(RenderGraphPassHandle pass) => GetPass(pass).Textures;

    public ReadOnlySpan<int> GetDependencies(RenderGraphPassHandle pass) => GetPass(pass).Dependencies;

    private RenderGraphPassDefinition GetPass(RenderGraphPassHandle pass)
    {
        if (pass.GraphId != PassGraphId || (uint)pass.Index >= (uint)PassCount)
            throw new ArgumentException("The pass does not belong to this render graph.", nameof(pass));
        return Passes[pass.Index];
    }
}

public readonly record struct RenderGraphBufferDefinition(
    RenderGraphBufferDescriptor Descriptor,
    bool IsImported,
    bool IsExported,
    RenderGraphBufferUsage ExportUsage);

public readonly record struct RenderGraphTextureDefinition(
    RenderGraphTextureDescriptor Descriptor,
    bool IsImported,
    bool IsExported,
    RenderGraphTextureUsage ExportUsage);

public readonly record struct RenderGraphBufferUse(
    int BufferIndex,
    RenderGraphAccess Access,
    RenderGraphBufferUsage Usage,
    RenderGraphBufferRange Range);

public readonly record struct RenderGraphTextureUse(
    int TextureIndex,
    RenderGraphAccess Access,
    RenderGraphTextureUsage Usage,
    RenderGraphTextureSubresourceRange Subresources,
    StoreOp Store);

internal sealed record RenderGraphPassDefinition(
    string Name,
    RenderGraphPassKind Kind,
    RenderGraphBufferUse[] Buffers,
    RenderGraphTextureUse[] Textures,
    int[] Dependencies,
    bool HasSideEffects);
