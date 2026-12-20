using System.Runtime.CompilerServices;
using Sia.RenderGraph;
using Sia.Shader.Compiler;
using Sia.Shader.Compiler.Model;

namespace Sia.Graphics.Compute;

public sealed class CompiledComputeCoroutine
{
    private readonly CompiledComputeShader[] _stages;
    private readonly int[][] _arguments;
    private readonly ConditionalWeakTable<ComputeGraph,
        Dictionary<(int Declaration, uint Size), RenderGraphBufferHandle>> _frames = new();

    public ComputeCoroutineCompilation Compilation { get; }
    public ReadOnlySpan<CompiledComputeShader> Stages => _stages;
    public uint FrameStride => Compilation.FrameStride;
    internal ComputeKernel? WavefrontKernel { get; }
    internal ReadOnlySpan<int> Arguments(int stage) => _arguments[stage];

    public static CompiledComputeCoroutine Compile(ShaderCompilationRequest request)
        => new(new ShaderCompiler().CompileCoroutine(request));

    public CompiledComputeCoroutine(ComputeCoroutineCompilation compilation)
    {
        ArgumentNullException.ThrowIfNull(compilation);
        Compilation = compilation;
        var slots = new Dictionary<uint, int>();
        foreach (var binding in compilation.Bindings)
            slots.Add(binding, slots.Count);
        _stages = new CompiledComputeShader[compilation.Stages.Count];
        _arguments = new int[_stages.Length][];
        for (var i = 0; i < _stages.Length; ++i) {
            var stage = _stages[i] = new(compilation.Stages[i]) {
                Wavefront = i == 0 && compilation.Wavefront is not null ? this : null
            };
            var arguments = _arguments[i] = new int[stage.Bindings.Count - 1];
            for (var j = 0; j < arguments.Length; ++j)
                arguments[j] = slots[stage.Bindings[j].Binding];
        }
        if (compilation.Wavefront is null) return;
        var parameters = new ComputeParameter[slots.Count + 1];
        foreach (var group in _stages.SelectMany(static s => s.Bindings.SkipLast(1)).GroupBy(static b => b.Binding)) {
            var first = group.First();
            var access = group.All(b => b.Access == first.Access) ? first.Access : RenderGraphAccess.ReadWrite;
            parameters[slots[group.Key]] = new(access, first.Usage);
        }
        parameters[^1] = new(RenderGraphAccess.Write);
        WavefrontKernel = new(_stages[0].EntryPoint + "_wavefront", parameters);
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
        foreach (var binding in bindings) {
            if (binding.Buffer == frame && binding.Range.Offset < size)
                throw new ArgumentException("Coroutine data overlaps the frame.", nameof(frame));
        }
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
        if (!frames.TryGetValue((first, size), out var frame)) {
            frame = graph.CreateBuffer(new($"{_stages[0].EntryPoint}.frame", size, RenderGraphBufferUsage.Storage));
            frames.Add((first, size), frame);
        }

        if (WavefrontKernel is null)
            return Record(graph, workgroups, frame, 0, _stages.Length, bindings);
        graph.Dispatch(WavefrontKernel, [.. bindings, frame]);
        return new(frame, first, graph.Count, workgroups);
    }

    private void ValidateBindings(ReadOnlySpan<ComputeBinding> bindings)
    {
        if (bindings.Length != Compilation.Bindings.Count)
            throw new ArgumentException("Wrong number of coroutine bindings.", nameof(bindings));
    }

    private ComputeCoroutineDispatch Record(ComputeGraph graph, WorkgroupSize workgroups, ComputeBinding frame,
        int start, int end, ReadOnlySpan<ComputeBinding> bindings)
    {
        var first = graph.Count;
        Span<ComputeBinding> resources = bindings.Length < 32
            ? stackalloc ComputeBinding[bindings.Length + 1] : new ComputeBinding[bindings.Length + 1];
        for (var i = start; i < end; ++i) {
            var arguments = _arguments[i];
            for (var j = 0; j < arguments.Length; ++j)
                resources[j] = bindings[arguments[j]];
            resources[arguments.Length] = frame;
            graph.Dispatch(_stages[i].Kernel, resources[..(arguments.Length + 1)]);
        }
        return new(frame.Buffer, first, graph.Count, workgroups);
    }
}

public readonly struct ComputeCoroutineDispatch
{
    private readonly RenderGraphBufferHandle _frame;
    private readonly int _first;
    private readonly int _end;
    private readonly WorkgroupSize _workgroups;

    internal ComputeCoroutineDispatch(RenderGraphBufferHandle frame, int first, int end, WorkgroupSize workgroups)
        => (_frame, _first, _end, _workgroups) = (frame, first, end, workgroups);

    public void Configure(ComputeBatch batch)
    {
        ArgumentNullException.ThrowIfNull(batch);
        var graph = batch.Plan.Graph;
        if (!_frame.IsValid || _end > graph.PassStatuses.Count)
            throw new ArgumentException("Missing coroutine dispatch.", nameof(batch));
        for (var i = _first; i < _end; ++i) {
            var status = graph.PassStatuses[i];
            if (!status.IsLive) continue;
            var buffers = graph.GetPass(status.Handle).Buffers;
            if (buffers.Count == 0 || buffers[^1].Buffer != _frame)
                throw new ArgumentException("Mismatched coroutine frame.", nameof(batch));
            batch.SetWorkgroups(i, _workgroups.X, _workgroups.Y, _workgroups.Z);
        }
    }
}
