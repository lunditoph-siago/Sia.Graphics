using Sia.RenderGraph;
using Sia.WebGPU;

namespace Sia.Graphics.Compute;

public sealed class ComputeProgram : IAsyncDisposable
{
    private readonly WgpuComputeDevice _device;
    private readonly ComputeQueue _queue;
    private readonly TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Lock _gate = new();
    private Task? _shutdown;
    private int _pending;

    public ComputePlan Plan { get; }

    public ComputeProgram(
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
        var available = new Dictionary<ComputeKernel, CompiledComputeShader>(shaders.Length);
        foreach (var shader in shaders) {
            ArgumentNullException.ThrowIfNull(shader);
            available[shader.Kernel] = shader;
            if (shader.Wavefront?.WavefrontKernel is { } wavefront)
                available[wavefront] = shader;
        }
        foreach (var command in plan.Commands) {
            if (command.Kernel is not { } kernel) continue;
            if (!available.TryGetValue(kernel, out var shader))
                throw new ArgumentException($"Missing shader for '{kernel.Name}'.", nameof(shaders));
            if (shader.Wavefront is { } coroutine && kernel == coroutine.WavefrontKernel) {
                for (var stage = 0; stage < coroutine.Stages.Length; ++stage) {
                    var arguments = coroutine.Arguments(stage);
                    for (var i = 0; i < arguments.Length; i++)
                        Validate(coroutine.Stages[stage].Bindings[i], arguments[i]);
                }
            }
            else for (var i = 0; i < shader.Bindings.Count; ++i) Validate(shader.Bindings[i], i);

            void Validate(ComputeBufferBinding binding, int index)
            {
                if (command.Pass.Buffers[index].Range.Size < binding.MinimumSize)
                    throw new ArgumentException($"Binding '{kernel.Name}.{binding.Name}' requires at least " +
                        $"{binding.MinimumSize} bytes.", nameof(plan));
            }
        }
        _device = WgpuComputeDevice.Create(device, queue, plan, kernel => {
            var shader = available[kernel];
            if (shader.Wavefront is { } coroutine && kernel == coroutine.WavefrontKernel)
                return new WgpuComputeKernel(device, new WavefrontScheduler(device, coroutine));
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
