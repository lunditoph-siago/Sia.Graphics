namespace Sia.Shader.Compiler;

public sealed class ComputeCoroutineCompilation
{
    public IReadOnlyList<ComputeShaderCompilation> Stages { get; }
    public IReadOnlyList<uint> Bindings { get; }
    public uint FrameStride { get; }
    public ulong MaxFrameSize { get; }
    public bool RequiresIterationLimit { get; }

    internal ComputeCoroutineCompilation(ComputeShaderCompilation[] stages, uint frameStride, ulong maxFrameSize,
        bool requiresIterationLimit)
    {
        Stages = Array.AsReadOnly(stages);
        Bindings = Array.AsReadOnly(stages.SelectMany(static stage => stage.Bindings[..^1])
            .Select(static b => b.Binding).Distinct().Order().ToArray());
        FrameStride = frameStride;
        MaxFrameSize = maxFrameSize;
        RequiresIterationLimit = requiresIterationLimit;
    }
}
