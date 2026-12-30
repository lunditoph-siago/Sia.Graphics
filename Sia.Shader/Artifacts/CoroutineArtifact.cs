using Sia.Shader.Layout;

namespace Sia.Shader.Artifacts;

public readonly record struct ComputeResource(string Name, uint Group, uint Binding, uint MinimumSize,
    BindingKind Kind, BindingAccess Access);

public sealed record ComputeStageArtifact(string EntryPoint, WorkgroupSize WorkgroupSize,
    IReadOnlyList<ComputeResource> Bindings, string Wgsl);

public sealed record CoroutineArtifact(IReadOnlyList<ComputeStageArtifact> Stages, IReadOnlyList<uint> Bindings,
    uint FrameStride, ulong MaxFrameSize, WavefrontArtifact? Wavefront);

public sealed record WavefrontArtifact(string Prepare, string? Gather, IReadOnlyList<string> Stages,
    int MaxStepsPerRound, uint HeaderSize, uint ArgumentSize, ulong MaxStorageSize)
{
    public int PipelineCount => Stages.Count;
    public string GetStage(int index) => Stages[index];

    public uint GetQueueSize(uint capacity)
    {
        var size = checked(HeaderSize + capacity * (Gather is null ? 2u : 3u) * sizeof(uint));
        if (size > MaxStorageSize) throw new ArgumentOutOfRangeException(nameof(capacity));
        return size;
    }
}
