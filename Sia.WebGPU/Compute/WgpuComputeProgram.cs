using Sia.RenderGraph;
using Sia.Graphics.Compute;

namespace Sia.WebGPU;

public sealed class WgpuComputeProgram : IAsyncDisposable
{
    private readonly WgpuComputeDevice _device;
    private readonly ComputeQueue _queue;
    private readonly TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Lock _gate = new();
    private Task? _shutdown;
    private int _pending;

    public ComputePlan Plan { get; }

    public WgpuComputeProgram(
        WgpuHandle<WGPUDevice> device,
        WgpuHandle<WGPUQueue> queue,
        ComputePlan plan,
        ReadOnlySpan<CompiledComputeShader> shaders,
        int maxInFlight = 2,
        IReadOnlyDictionary<RenderGraphBufferHandle, WgpuHandle<WGPUBuffer>>? imports = null,
        WgpuHandle<WGPUInstance> instance = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        Plan = plan;
        var available = plan.ValidateShaders(shaders);
        _device = WgpuComputeDevice.Create(device, queue, plan, kernel => {
            var shader = available[kernel];
            if (shader.Wavefront is { } coroutine && kernel == coroutine.WavefrontKernel)
                return new WgpuComputeKernel(device, new WavefrontScheduler(device, coroutine));
            if (shader.Bindings.Any(static b => b.Group != 0))
                throw new NotSupportedException("The WebGPU compute graph executor requires group zero.");
            return new WgpuComputeKernel(device, shader.Wgsl, null, [.. shader.Bindings.Select(static b => b.Binding)]);
        }, maxInFlight, imports, instance);
        _queue = new(_device.HasLoops ? 1 : maxInFlight);
    }

    public async Task SubmitAsync(
        Action<ComputeBatch>? configure = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate) {
            ObjectDisposedException.ThrowIf(_shutdown is not null, this);
            ++_pending;
        }
        try {
            var batch = ComputeBatch.Create(Plan, configure);
            await _queue.SubmitAsync(Plan, (_, slot) => _device.SubmitAsync(slot, batch, cancellationToken), cancellationToken);
        }
        finally {
            lock (_gate) {
                if (--_pending == 0 && _shutdown is not null) _drained.TrySetResult();
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (_gate) {
            if (_pending == 0) _drained.TrySetResult();
            return new(_shutdown ??= ShutdownAsync());
        }
    }

    private async Task ShutdownAsync()
    {
        await _drained.Task;
        _device.Dispose();
    }
}
