using Sia.Shader.Compiler;
using Sia.WebGPU;

namespace Sia.Graphics.Compute;

internal sealed class WavefrontScheduler : IWgpuComputeLoop
{
    private readonly int _roundsPerSubmission;
    private readonly WgpuHandle<WGPUDevice> _device;
    private readonly CompiledComputeCoroutine _coroutine;
    private readonly ComputeWavefrontCompilation _source;
    private readonly WgpuComputeKernel[] _stages;
    private readonly WgpuComputeKernel _prepare;
    private readonly WgpuComputeKernel? _gather;
    private readonly WgpuHandle<WGPUBindGroup>[] _groups;
    private WgpuHandle<WGPUBuffer> _queue;
    private WgpuHandle<WGPUBuffer> _arguments;
    private uint _size;

    public WavefrontScheduler(WgpuHandle<WGPUDevice> device, CompiledComputeCoroutine coroutine)
    {
        _device = device;
        _coroutine = coroutine;
        _source = coroutine.Compilation.Wavefront!;
        _roundsPerSubmission = _source.StepsPerRound == 1 ? 32 : 4;
        _stages = new WgpuComputeKernel[_source.PipelineCount];
        _groups = new WgpuHandle<WGPUBindGroup>[_stages.Length];
        var limits = Wgpu.GetLimits(device);
        try {
            _prepare = new(device, _source.Prepare, null, 0, 1);
            if (_source.Gather is { } gather)
                _gather = new(device, gather, null, 0, 1);
            for (var i = 0; i < _stages.Length; i++) {
                var stage = coroutine.Stages[i];
                if (stage.Bindings.Count(b => b.Usage == RenderGraph.RenderGraphBufferUsage.Storage) >=
                    limits.MaxStorageBuffersPerShaderStage)
                    throw new NotSupportedException("The device has no storage binding available for the wavefront queue.");
                _stages[i] = new(device, _source.GetStage(i), null,
                    [.. stage.Bindings.Select(b => b.Binding), stage.Bindings[^1].Binding + 1]);
            }
            _arguments = Buffer(_source.ArgumentSize, WGPUBufferUsage.Indirect | WGPUBufferUsage.CopySrc);
        }
        catch {
            Dispose();
            throw;
        }
    }

    private WgpuHandle<WGPUBuffer> Buffer(uint size, WGPUBufferUsage usage)
    {
        var descriptor = WGPUBufferDescriptor.Default;
        descriptor.Usage = WGPUBufferUsage.Storage | usage;
        descriptor.Size = size;
        return Wgpu.CreateBuffer(_device, descriptor);
    }

    public void Encode(WgpuRenderGraphPassContext context, (uint X, uint Y, uint Z) groups,
        bool first, WgpuHandle<WGPUBuffer> status)
    {
        var encoder = context.CommandEncoder;
        var frame = context.Pass.Buffers[^1];
        var bytes = _coroutine.GetFrameSize(new(groups.X, groups.Y, groups.Z));
        if (bytes != frame.Range.Size)
            throw new InvalidOperationException("The configured workgroups do not match the wavefront frame.");
        var size = _source.GetQueueSize(bytes / _coroutine.FrameStride);
        if (_size < size) {
            var limits = Wgpu.GetLimits(_device);
            if (size > limits.MaxStorageBufferBindingSize || size > limits.MaxBufferSize)
                throw new NotSupportedException("The wavefront queue exceeds the device buffer limit.");
            var buffer = Buffer(size, WGPUBufferUsage.CopyDst);
            Wgpu.Release(ref _queue);
            _queue = buffer;
            _size = size;
        }
        if (first) Wgpu.ClearBuffer(encoder, _queue, 0, _source.HeaderSize);
        var prepare = default(WgpuHandle<WGPUBindGroup>);
        var gather = default(WgpuHandle<WGPUBindGroup>);
        var pass = default(WgpuHandle<WGPUComputePassEncoder>);
        try {
            var queue = Entry(0, _queue, 0, size);
            prepare = _prepare.CreateGroup([queue, Entry(1, _arguments, 0, _source.ArgumentSize)]);
            if (_gather is not null)
                gather = _gather.CreateGroup([queue, Entry(1, context.GetBuffer(frame.Buffer), frame.Range.Offset, bytes)]);
            for (var i = first ? 0 : 1; i < _stages.Length; i++)
                _groups[i] = CreateGroup(context, i, size);
            pass = Wgpu.BeginComputePass(encoder);
            try {
                if (first) {
                    _stages[0].Bind(pass, _groups[0]);
                    Wgpu.DispatchWorkgroups(pass, groups.X, groups.Y, groups.Z);
                    _prepare.Bind(pass, prepare);
                    Wgpu.DispatchWorkgroups(pass, 1);
                }
                for (var round = 0; round < _roundsPerSubmission; round++) {
                    if (_gather is not null) {
                        _gather.Bind(pass, gather);
                        Wgpu.DispatchWorkgroupsIndirect(pass, _arguments, sizeof(uint));
                    }
                    for (var i = 1; i < _stages.Length; i++) {
                        _stages[i].Bind(pass, _groups[i]);
                        Wgpu.DispatchWorkgroupsIndirect(pass, _arguments, (1 + 3 * (ulong)i) * sizeof(uint));
                    }
                    _prepare.Bind(pass, prepare);
                    Wgpu.DispatchWorkgroups(pass, 1);
                }
            }
            finally {
                Wgpu.EndComputePass(pass);
            }
            Wgpu.CopyBufferToBuffer(encoder, _arguments, 0, status, 0, sizeof(uint));
        }
        finally {
            Wgpu.Release(ref pass);
            Wgpu.Release(ref prepare);
            Wgpu.Release(ref gather);
            for (var i = 0; i < _groups.Length; i++) Wgpu.Release(ref _groups[i]);
        }
    }

    private WgpuHandle<WGPUBindGroup> CreateGroup(WgpuRenderGraphPassContext context, int index, uint size)
    {
        var bindings = _coroutine.Stages[index].Bindings;
        var slots = _coroutine.Arguments(index);
        Span<WGPUBindGroupEntry> entries = bindings.Count < 16
            ? stackalloc WGPUBindGroupEntry[bindings.Count + 1] : new WGPUBindGroupEntry[bindings.Count + 1];
        for (var i = 0; i < bindings.Count; i++) {
            var access = i == slots.Length ? context.Pass.Buffers[^1] : context.Pass.Buffers[slots[i]];
            entries[i] = Entry(bindings[i].Binding, context.GetBuffer(access.Buffer), access.Range.Offset, access.Range.Size);
        }
        entries[^1] = Entry(bindings[^1].Binding + 1, _queue, 0, size);
        return _stages[index].CreateGroup(entries);
    }

    private static unsafe WGPUBindGroupEntry Entry(uint binding, WgpuHandle<WGPUBuffer> buffer, ulong offset, ulong size)
    {
        var entry = WGPUBindGroupEntry.Default;
        entry.Binding = binding;
        entry.Buffer = (WGPUBuffer*)buffer.DangerousGetHandle();
        entry.Offset = offset;
        entry.Size = size;
        return entry;
    }

    public void Dispose()
    {
        foreach (var stage in _stages) stage?.Dispose();
        _prepare?.Dispose();
        _gather?.Dispose();
        Wgpu.Release(ref _arguments);
        Wgpu.Release(ref _queue);
    }
}
