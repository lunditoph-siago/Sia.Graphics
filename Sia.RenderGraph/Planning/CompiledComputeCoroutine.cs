using System.Runtime.CompilerServices;
using Sia.RenderGraph;
using Sia.Shader.Artifacts;
using Sia.Shader.Layout;

namespace Sia.Graphics.Compute;

public sealed class CompiledComputeCoroutine
{
    private readonly CompiledComputeShader[] _stages;
    private readonly int[][] _arguments;
    private readonly ConditionalWeakTable<ComputeGraph, Dictionary<int, RenderGraphBufferHandle>> _frames = new();

    public CoroutineArtifact Compilation { get; }
    public ReadOnlySpan<CompiledComputeShader> Stages => _stages;
    public uint FrameStride => Compilation.FrameStride;
    public ComputeKernel? WavefrontKernel { get; }
    public ReadOnlySpan<int> Arguments(int stage) => _arguments[stage];

    public CompiledComputeCoroutine(CoroutineArtifact compilation)
    {
        ArgumentNullException.ThrowIfNull(compilation);
        if (compilation.Stages.Count == 0 || compilation.FrameStride == 0)
            throw new ArgumentException("Expected at least one stage and a nonzero frame stride.", nameof(compilation));
        Compilation = compilation with {
            Bindings = Array.AsReadOnly(compilation.Bindings.ToArray()),
            Stages = Array.AsReadOnly(compilation.Stages.Select(static stage =>
                stage with { Bindings = Array.AsReadOnly(stage.Bindings.ToArray()) }).ToArray()),
            Wavefront = compilation.Wavefront is { } wavefront
                ? wavefront with { Stages = Array.AsReadOnly(wavefront.Stages.ToArray()) }
                : null
        };
        var slots = new Dictionary<uint, int>();
        foreach (var binding in Compilation.Bindings)
            slots.Add(binding, slots.Count);
        _stages = new CompiledComputeShader[Compilation.Stages.Count];
        _arguments = new int[_stages.Length][];
        for (var i = 0; i < _stages.Length; ++i) {
            var stage = _stages[i] = new(Compilation.Stages[i]) {
                Wavefront = i == 0 && Compilation.Wavefront is not null ? this : null
            };
            if (stage.Bindings.Count == 0 || stage.Bindings.Count - 1 > slots.Count)
                throw new ArgumentException("Expected data bindings followed by a frame binding.", nameof(compilation));
            var arguments = _arguments[i] = new int[stage.Bindings.Count - 1];
            for (var j = 0; j < arguments.Length; ++j)
                if (!slots.TryGetValue(stage.Bindings[j].Binding, out arguments[j]))
                    throw new ArgumentException("Unknown coroutine binding.", nameof(compilation));
        }
        if (Compilation.Wavefront is null) return;
        if (Compilation.Wavefront.PipelineCount == 0 || Compilation.Wavefront.PipelineCount > _stages.Length)
            throw new ArgumentException("Invalid wavefront pipeline count.", nameof(compilation));
        var parameters = new ComputeParameter[slots.Count + 1];
        foreach (var group in _stages.SelectMany(static s => s.Bindings.SkipLast(1)).GroupBy(static b => b.Binding)) {
            var first = group.First();
            var access = group.All(b => b.Access == first.Access) ? first.Access : RenderGraphAccess.ReadWrite;
            parameters[slots[group.Key]] = new(access, first.Usage);
        }
        parameters[^1] = new(RenderGraphAccess.Write);
        WavefrontKernel = new(_stages[0].EntryPoint + "_wavefront", _stages[0].WorkgroupSize, parameters);
    }

    public uint GetFrameSize(WorkgroupSize workgroups)
    {
        if (workgroups.X is 0 or > 65535 || workgroups.Y is 0 or > 65535 || workgroups.Z is 0 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(workgroups));
        var local = _stages[0].WorkgroupSize;
        var size = checked(workgroups.X * workgroups.Y * workgroups.Z * local.X * local.Y * local.Z * FrameStride);
        if (size > Compilation.MaxFrameSize)
            throw new ArgumentOutOfRangeException(nameof(workgroups), "The frame exceeds the target storage buffer size.");
        return size;
    }

    public ComputeCoroutineDispatch DispatchStage(ComputeGraph graph, int stageIndex, WorkgroupSize workgroups,
        RenderGraphBufferHandle frame, params ReadOnlySpan<ComputeBinding> bindings)
    {
        ArgumentNullException.ThrowIfNull(graph);
        if ((uint)stageIndex >= _stages.Length) throw new ArgumentOutOfRangeException(nameof(stageIndex));
        ValidateBindings(bindings);
        var size = GetFrameSize(workgroups);
        CheckOverlap(frame, size, bindings);
        return Record(graph, workgroups, new(frame, new(0, size)), stageIndex, stageIndex + 1, bindings);
    }

    public ComputeCoroutineDispatch Dispatch(ComputeGraph graph, WorkgroupSize workgroups,
        params ReadOnlySpan<ComputeBinding> bindings)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ValidateBindings(bindings);
        var first = graph.Count;
        var size = GetFrameSize(workgroups);
        Compilation.Wavefront?.GetQueueSize(size / FrameStride);
        var frames = _frames.GetValue(graph, static _ => new());
        if (frames.TryGetValue(first, out var slot)) CheckOverlap(slot, size, bindings);
        var limit = Math.Min(Compilation.MaxFrameSize, uint.MaxValue) / FrameStride * FrameStride;
        var recording = new ComputeGraph.CoroutineRecording(graph, slot, _stages[0].EntryPoint, size, limit);
        try {
            var frame = recording.Frame;
            ComputeCoroutineDispatch dispatch;
            if (WavefrontKernel is null) {
                dispatch = Record(graph, workgroups, frame, 0, _stages.Length, bindings);
            }
            else {
                graph.Dispatch(WavefrontKernel, [.. bindings, frame]);
                dispatch = new(graph, frame.Buffer, first, workgroups);
            }
            if (!slot.IsValid) frames.Add(first, frame.Buffer);
            recording.Commit();
            return dispatch;
        }
        catch {
            recording.Rollback();
            throw;
        }
    }

    private void ValidateBindings(ReadOnlySpan<ComputeBinding> bindings)
    {
        if (bindings.Length != Compilation.Bindings.Count)
            throw new ArgumentException("Wrong number of coroutine bindings.", nameof(bindings));
    }

    private static void CheckOverlap(RenderGraphBufferHandle frame, uint size, ReadOnlySpan<ComputeBinding> bindings)
    {
        foreach (var binding in bindings) {
            if (binding.Buffer == frame && binding.Range.Offset < size)
                throw new ArgumentException("Coroutine data overlaps the frame.", nameof(frame));
        }
    }

    private ComputeCoroutineDispatch Record(ComputeGraph graph, WorkgroupSize workgroups, ComputeBinding frame,
        int start, int end, ReadOnlySpan<ComputeBinding> bindings)
    {
        var first = graph.Count;
        var resources = bindings.Length < 32
            ? stackalloc ComputeBinding[bindings.Length + 1] : new ComputeBinding[bindings.Length + 1];
        for (var i = start; i < end; ++i) {
            var arguments = _arguments[i];
            for (var j = 0; j < arguments.Length; ++j)
                resources[j] = bindings[arguments[j]];
            resources[arguments.Length] = frame;
            graph.Dispatch(_stages[i].Kernel, resources[..(arguments.Length + 1)]);
        }
        return new(graph, frame.Buffer, first, workgroups);
    }
}

public readonly struct ComputeCoroutineDispatch
{
    private readonly RenderGraphBufferHandle _frame;
    private readonly ComputeGraph.CommandSnapshot _stages;
    private readonly int _first;
    private readonly WorkgroupSize _workgroups;

    internal ComputeCoroutineDispatch(ComputeGraph graph, RenderGraphBufferHandle frame, int first, WorkgroupSize workgroups)
    {
        _frame = frame;
        _stages = new(graph, first);
        _first = first;
        _workgroups = workgroups;
    }

    public void Configure(ComputeBatch batch)
    {
        ArgumentNullException.ThrowIfNull(batch);
        var graph = batch.Plan.Graph;
        var recording = batch.Plan.Recording;
        if (!_frame.IsValid || _frame.Index >= graph.Buffers.Count || graph.Buffers[_frame.Index].Handle != _frame ||
            _first + _stages.Count > recording.Count)
            throw new ArgumentException("Missing coroutine dispatch.", nameof(batch));
        if (!recording.Matches(_first, _stages))
            throw new ArgumentException("Mismatched coroutine dispatch.", nameof(batch));
        for (var i = _first; i < _first + _stages.Count; ++i) {
            if (!graph.PassStatuses[i].IsLive) continue;
            batch.SetWorkgroups(i, _workgroups.X, _workgroups.Y, _workgroups.Z);
        }
    }
}
