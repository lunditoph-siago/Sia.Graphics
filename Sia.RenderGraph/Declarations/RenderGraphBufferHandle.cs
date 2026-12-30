namespace Sia.RenderGraph;

public readonly record struct RenderGraphBufferHandle
{
    internal RenderGraphBufferHandle(int graphId, int index)
    {
        GraphId = graphId;
        Index = index;
    }

    public int GraphId { get; }
    public int Index { get; }
    public bool IsValid => GraphId != 0;
}
