namespace Sia.RenderGraph;

public readonly record struct RenderGraphTextureHandle
{
    internal RenderGraphTextureHandle(int graphId, int index)
    {
        GraphId = graphId;
        Index = index;
    }

    public int GraphId { get; }
    public int Index { get; }
    public bool IsValid => GraphId != 0;
}
