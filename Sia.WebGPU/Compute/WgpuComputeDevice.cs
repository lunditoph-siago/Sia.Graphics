using Sia.RenderGraph;

namespace Sia.WebGPU;

public sealed class WgpuComputeDevice : IDisposable
{
    private sealed class DeviceGate(WgpuHandle<WGPUDevice> device)
    {
        private static readonly Dictionary<WgpuHandle<WGPUDevice>, DeviceGate> s_Gates = [];
        private int _owners;

        public static DeviceGate Acquire(WgpuHandle<WGPUDevice> device)
        {
            lock (s_Gates) {
                if (!s_Gates.TryGetValue(device, out var gate)) s_Gates.Add(device, gate = new(device));
                ++gate._owners;
                return gate;
            }
        }

        public void Release()
        {
            lock (s_Gates) {
                if (--_owners == 0) s_Gates.Remove(device);
            }
        }
    }

    private sealed class Slot
    {
        public readonly Dictionary<RenderGraphBufferHandle, WgpuHandle<WGPUBuffer>> Readbacks = [];
        public bool Busy;
    }

    private const WGPUBufferUsage k_StagingUsage = WGPUBufferUsage.MapRead | WGPUBufferUsage.CopyDst;
    private readonly DeviceGate _gate;
    private readonly ComputePlan _plan;
    private readonly Slot[] _slots;
    private readonly WgpuRenderGraphBindings _bindings;
    private readonly WgpuRenderGraphExecutionScratch _scratch = new();
    private readonly WgpuRenderGraphResourcePool _pool = new();
    private readonly WgpuRenderGraphViewCache _views = new();
    private readonly Dictionary<ComputeKernel, WgpuComputeKernel> _kernels = [];
    private readonly Dictionary<RenderGraphBufferHandle, (WgpuHandle<WGPUBuffer> Buffer, WGPUBufferUsage Usage)> _imports = [];
    private WgpuHandle<WGPUInstance> _instance;
    private WgpuHandle<WGPUDevice> _device;
    private WgpuHandle<WGPUQueue> _queue;
    private ComputeBatch? _encoding;
    private bool _disposed;

    public bool HasLoops { get; private set; }

    private WgpuComputeDevice(DeviceGate gate, ComputePlan plan, int maxInFlight)
    {
        _gate = gate;
        _plan = plan;
        _bindings = new(WgpuRenderGraphLowerer.Lower(plan.Graph, readbackExports: true));
        _slots = new Slot[maxInFlight];
        for (var i = 0; i < _slots.Length; ++i) _slots[i] = new();
    }

    public static WgpuComputeDevice Create(
        WgpuHandle<WGPUDevice> device,
        WgpuHandle<WGPUQueue> queue,
        ComputePlan plan,
        Func<ComputeKernel, WgpuComputeKernel> createKernel,
        int maxInFlight,
        IReadOnlyDictionary<RenderGraphBufferHandle, WgpuHandle<WGPUBuffer>>? imports = null,
        WgpuHandle<WGPUInstance> instance = default)
    {
        if (device.IsNull) throw new ArgumentException("The WebGPU device is null.", nameof(device));
        if (queue.IsNull) throw new ArgumentException("The WebGPU queue is null.", nameof(queue));
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(createKernel);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxInFlight);
        var gate = DeviceGate.Acquire(device);
        lock (gate) {
            WgpuComputeDevice? result = null;
            try {
                result = new(gate, plan, maxInFlight);
                result._device = Wgpu.Retain(device);
                result._queue = Wgpu.Retain(queue);
                if (!instance.IsNull && !OperatingSystem.IsBrowser()) {
                    result._instance = Wgpu.Retain(instance);
                }
                result.CreateHandlers(createKernel);
                result.BindImports(imports);
                return result;
            }
            catch {
                if (result is null) gate.Release();
                else result.Dispose();
                throw;
            }
        }
    }

    private void CreateHandlers(Func<ComputeKernel, WgpuComputeKernel> createKernel)
    {
        _bindings.SetComputeHandlers(_plan, kernel => {
            if (!_kernels.TryGetValue(kernel, out var pipeline)) {
                pipeline = createKernel(kernel) ??
                    throw new InvalidOperationException($"Missing pipeline for '{kernel.Name}'.");
                _kernels.Add(kernel, pipeline);
                HasLoops |= pipeline.IsLoop;
            }
            return pipeline;
        }, index => _encoding!.GetWorkgroups(index));
    }

    private void BindImports(
        IReadOnlyDictionary<RenderGraphBufferHandle, WgpuHandle<WGPUBuffer>>? imports)
    {
        if (imports is not null) {
            var unique = new HashSet<WgpuHandle<WGPUBuffer>>();
            foreach (var (key, handle) in imports) {
                if (!unique.Add(handle))
                    throw new ArgumentException("Distinct graph resources cannot alias a WebGPU buffer.", nameof(imports));
                _bindings.Bind(key, handle);
            }
        }
        foreach (var item in _bindings.Plan.Buffers) {
            var resource = item.Resource;
            if (!resource.IsImported || !resource.Lifetime.IsUsed) continue;
            var usage = item.Usage;
            if (_bindings.TryGetBuffer(resource.Handle, out var buffer)) {
                usage = item.ValidateImported(buffer);
                buffer = Wgpu.Retain(buffer);
            }
            else {
                usage |= WGPUBufferUsage.CopySrc | WGPUBufferUsage.CopyDst;
                buffer = (item with { Usage = usage }).Create(_device);
                _bindings.Bind(resource.Handle, buffer);
            }
            _imports.Add(resource.Handle, (buffer, usage));
            _bindings.MarkValidated(resource.Handle);
        }
    }

    public Task SubmitAsync(
        int slot,
        ComputeBatch batch,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(batch);
        batch.ValidateSubmission(_plan);
        if ((uint)slot >= (uint)_slots.Length) throw new ArgumentOutOfRangeException(nameof(slot));
        cancellationToken.ThrowIfCancellationRequested();
        var current = _slots[slot];
        lock (_gate) {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (current.Busy || HasLoops && _slots.Any(static s => s.Busy))
                throw new InvalidOperationException("The WebGPU execution slot is already in flight.");
            current.Busy = true;
            return ExecuteAsync(current, batch, cancellationToken);
        }
    }

    private async Task ExecuteAsync(
        Slot slot,
        ComputeBatch batch,
        CancellationToken cancellationToken)
    {
        try {
            PrepareTransfers(slot, batch);
            if (HasLoops) {
                await ExecuteLoopsAsync(slot, batch, cancellationToken);
            }
            else {
                _encoding = batch;
                try {
                    WgpuRenderGraphExecutor.ExecutePlan(
                        _device,
                        _queue,
                        _bindings.Plan,
                        _bindings,
                        _views,
                        _scratch,
                        out _,
                        _pool,
                        captureExports: false,
                        readbacks: slot.Readbacks);
                }
                finally {
                    _encoding = null;
                }
                await WaitAsync(BeginCompletion(slot, batch));
            }
            cancellationToken.ThrowIfCancellationRequested();
        }
        finally {
            lock (_gate) {
                foreach (var (key, buffer) in slot.Readbacks)
                    _pool.ReturnBuffer(_plan.Graph.GetBuffer(key).Descriptor, k_StagingUsage, buffer);
                slot.Readbacks.Clear();
                slot.Busy = false;
                if (_disposed && !_slots.Any(s => s.Busy)) ReleaseResources();
            }
        }
    }

    private void PrepareTransfers(Slot slot, ComputeBatch batch)
    {
        foreach (var key in batch.Uploads.Keys) {
            if ((_imports[key].Usage & WGPUBufferUsage.CopyDst) == 0)
                throw new InvalidOperationException("Uploading to a WebGPU buffer requires CopyDst usage.");
        }
        foreach (var key in batch.Readbacks.Keys) {
            if (_imports.TryGetValue(key, out var imported) && (imported.Usage & WGPUBufferUsage.CopySrc) == 0)
                throw new InvalidOperationException("Reading back a WebGPU buffer requires CopySrc usage.");
            var descriptor = _plan.Graph.GetBuffer(key).Descriptor;
            slot.Readbacks.Add(key, _pool.RentBuffer(_device, descriptor, k_StagingUsage));
        }
        foreach (var (key, source) in batch.Uploads)
            Wgpu.WriteBuffer(_queue, _imports[key].Buffer, source.Span);
    }

    private Task BeginCompletion(Slot slot, ComputeBatch batch)
    {
        var completion = Wgpu.OnSubmittedWorkDoneAsync(_queue);
        if (slot.Readbacks.Count == 0) return completion;
        var tasks = new Task[slot.Readbacks.Count + 1];
        tasks[0] = completion;
        var i = 1;
        foreach (var (key, buffer) in slot.Readbacks)
            tasks[i++] = ReadAsync(buffer, batch.Readbacks[key]);
        return Task.WhenAll(tasks);
    }

    private Task WaitAsync(Task completion) => _instance.IsNull ? completion : PumpAsync(completion);

    private async Task PumpAsync(Task completion)
    {
        while (!completion.IsCompleted) {
            lock (_gate) Wgpu.ProcessEvents(_instance);
            if (!completion.IsCompleted) await Task.WhenAny(completion, Task.Delay(1));
        }
        await completion;
    }

    private async Task ExecuteLoopsAsync(
        Slot slot,
        ComputeBatch batch,
        CancellationToken cancellationToken)
    {
        var status = new byte[sizeof(uint)];
        var descriptor = new RenderGraphBufferDescriptor("Compute loop status", sizeof(uint));
        var groups = _plan.Graph.PassGroups;
        _scratch.BeginExecution(_device, _bindings, _pool);
        try {
            _encoding = batch;
            WgpuRenderGraphExecutor.CreateResources(_bindings, _scratch);
            _scratch._loopStatus = _pool.RentBuffer(_device, descriptor, k_StagingUsage);

            var start = 0;
            Task completion;
            for (var index = 0; index < groups.Count; ++index) {
                var command = _plan.Commands[groups[index].StartExecutionIndex];
                if (command.Kernel is not { } kernel || !_kernels[kernel].IsLoop) continue;
                _scratch._firstIteration = true;
                do {
                    cancellationToken.ThrowIfCancellationRequested();
                    lock (_gate) {
                        ObjectDisposedException.ThrowIf(_disposed, this);
                        WgpuRenderGraphExecutor.SubmitGroups(
                            _queue,
                            _bindings,
                            _views,
                            _scratch,
                            start,
                            index + 1,
                            start == 0 && _scratch._firstIteration ? _plan.Graph.InitialBufferClears : default);
                        completion = ReadAsync(_scratch._loopStatus, status);
                    }
                    await WaitAsync(completion);
                    start = index;
                    _scratch._firstIteration = false;
                } while (BitConverter.ToUInt32(status) != 0);
                start = index + 1;
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (start == groups.Count && slot.Readbacks.Count == 0) return;
            lock (_gate) {
                WgpuRenderGraphExecutor.SubmitGroups(
                    _queue,
                    _bindings,
                    _views,
                    _scratch,
                    start,
                    groups.Count,
                    initialBufferClears: default,
                    slot.Readbacks);
                completion = BeginCompletion(slot, batch);
            }
            await WaitAsync(completion);
        }
        finally {
            lock (_gate) {
                _encoding = null;
                try {
                    _pool.ReturnBuffer(descriptor, k_StagingUsage, _scratch._loopStatus);
                }
                finally {
                    WgpuRenderGraphExecutor.ReleaseResources(_bindings.Plan, _views, _scratch);
                }
            }
        }
    }

    private async Task ReadAsync(WgpuHandle<WGPUBuffer> buffer, Memory<byte> destination)
    {
        await Wgpu.BeginBufferMap(buffer, 0, (ulong)destination.Length);
        lock (_gate) {
            try {
                Wgpu.GetMappedRangeReadOnly<byte>(buffer, 0, destination.Length).CopyTo(destination.Span);
            }
            finally {
                Wgpu.UnmapBuffer(buffer);
            }
        }
    }

    public void Dispose()
    {
        lock (_gate) {
            if (_disposed) return;
            _disposed = true;
            if (!_slots.Any(s => s.Busy)) ReleaseResources();
        }
    }

    private void ReleaseResources()
    {
        foreach (var kernel in _kernels.Values) kernel.Dispose();
        foreach (var (buffer, _) in _imports.Values) {
            var handle = buffer;
            Wgpu.Release(ref handle);
        }
        _pool.Dispose();
        _views.Dispose();
        Wgpu.Release(ref _queue);
        Wgpu.Release(ref _device);
        Wgpu.Release(ref _instance);
        _gate.Release();
    }
}
