using Sia.Graphics;
using Commands = Sia.D3D12.ComPtr<Sia.D3D12.Native.ID3D12GraphicsCommandList>;

namespace Sia.D3D12;

public sealed partial class Dx12GraphicsDevice
{
    private const int k_FrameCount = 3;
    private readonly Queue<Submission> _inFlight = new(k_FrameCount);
    private Submission? _recording;
    private Task _completion = Task.CompletedTask;
    private ulong _value;
    private volatile bool _quarantined;

    private sealed class Submission : IDisposable
    {
        private readonly ComPtr<ID3D12CommandAllocator> _allocator;
        public Commands Commands { get; }
        public ComPtr<ID3D12Resource>? Upload { get; set; }
        public ulong Point { get; set; }

        public Submission(ComPtr<ID3D12Device> device)
        {
            _allocator = Dx12.CreateCommandAllocator(device);
            try {
                Commands = Dx12.CreateCommandList(device, _allocator);
            }
            catch {
                _allocator.Dispose();
                throw;
            }
        }

        public void Reset()
        {
            Upload?.Dispose();
            Upload = null;
            Dx12.Reset(_allocator);
            Dx12.Reset(Commands, _allocator);
        }

        public void Dispose()
        {
            Commands.Dispose();
            _allocator.Dispose();
            Upload?.Dispose();
        }
    }

    protected override Commands BeginCore()
    {
        try {
            var completed = _inFlight.Count == 0 ? 0 : Dx12.GetCompletedValue(_fence);
            if (_inFlight.TryPeek(out var oldest) && (_inFlight.Count == k_FrameCount || completed >= oldest.Point)) {
                // Apply backpressure only at the bounded allocator limit, never at Present.
                if (completed < oldest.Point) Dx12.Wait(_fence, oldest.Point);
                _recording = _inFlight.Dequeue();
                _recording.Reset();
            }
            else _recording = new Submission(Device);
            return _recording.Commands;
        }
        catch (Exception error) {
            _recording?.Dispose();
            _recording = null;
            if (DeviceRemoved(error)) throw new DeviceLostException("D3D12 device lost while beginning a command list.", error);
            throw;
        }
    }

    protected override void SubmitCore(Commands commands)
    {
        try {
            Dx12.Close(commands);
            var point = checked(++_value);
            Dx12.ExecuteCommandList(_queue, commands);
            // Execute is irreversible. EndCore must no longer treat this list as
            // abandoned, even if enqueuing the completion signal fails.
            _recording!.Point = point;
            _inFlight.Enqueue(_recording);
            _recording = null;
            _completion = SignalCompletion(point);
        }
        catch (Exception error) when (DeviceRemoved(error)) {
            throw new DeviceLostException("D3D12 device lost while submitting a command list.", error);
        }
    }

    protected override void EndCore(Commands commands)
    {
        // Successful submissions transfer ownership to the queue. An abandoned or
        // unclosable list must be destroyed before its allocator can be released.
        _recording?.Dispose();
        _recording = null;
    }

    protected override Task CompletionCore() => _completion;

    private Task SignalCompletion(ulong point)
    {
        try {
            Dx12.EnqueueSignal(_queue, _fence, point);
        }
        catch (Exception error) when (!DeviceRemoved(error)) {
            // Signal may fail after Execute. Retry on the ordered queue and
            // establish completion before allowing this allocator to be reused.
            try {
                Dx12.EnqueueSignal(_queue, _fence, point);
                Dx12.Wait(_fence, point);
                return Task.CompletedTask;
            }
            catch (Exception retry) when (!DeviceRemoved(retry)) {
                return QuarantineAsync(point, retry, signalPending: true);
            }
        }
        return ObserveAsync(point);
    }

    // Keep the ticket pending so the base device retains descriptors, pipelines,
    // buffers and frame owners. Only native removal or a real fence proves safety.
    private async Task QuarantineAsync(ulong point, Exception cause, bool signalPending)
    {
        _quarantined = true;
        var delay = 100;
        while (!NativeDeviceLost) {
            await Task.Delay(delay).ConfigureAwait(false);
            try {
                if (Dx12.GetCompletedValue(_fence) >= point) break;
                if (signalPending) {
                    Dx12.EnqueueSignal(_queue, _fence, point);
                    signalPending = false;
                }
            }
            catch (Exception error) {
                if (DeviceRemoved(error)) break;
            }
            delay = Math.Min(5000, delay * 2);
        }
        throw new DeviceLostException("D3D12 could not reliably track the submitted commands.", cause);
    }

    private async Task ObserveAsync(ulong point)
    {
        try {
            if (Dx12.GetCompletedValue(_fence) >= point) return;
            using var signal = new EventWaitHandle(false, EventResetMode.AutoReset);
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var registration = ThreadPool.RegisterWaitForSingleObject(signal,
                static (state, _) => ((TaskCompletionSource)state!).TrySetResult(),
                completion, Timeout.Infinite, executeOnlyOnce: true);
            try {
                Dx12.SetEventOnCompletion(_fence, point, signal);
                await completion.Task.ConfigureAwait(false);
            }
            finally {
                registration.Unregister(null);
            }
            // Device removal also wakes the event, with a sentinel completed value.
            Dx12.GetCompletedValue(_fence);
        }
        catch (Exception error) when (DeviceRemoved(error)) {
            throw new DeviceLostException("D3D12 device lost while waiting for a submission.", error);
        }
        catch {
            // If event registration failed, do not report completion and retire
            // descriptors while the command list is still using them.
            try {
                Dx12.Wait(_fence, point);
            }
            catch (Exception error) when (DeviceRemoved(error)) {
                throw new DeviceLostException("D3D12 device lost while waiting for a submission.", error);
            }
            catch (Exception error) {
                await QuarantineAsync(point, error, signalPending: false).ConfigureAwait(false);
            }
        }
    }

    private void DrainPresentation()
    {
        if (IsLost) return;
        // Present is queued after its render ticket. Include the flip itself
        // before releasing indirect references on resize or chain destruction.
        var point = checked(++_value);
        Dx12.EnqueueSignal(_queue, _fence, point);
        Dx12.Wait(_fence, point);
        while (_inFlight.TryDequeue(out var slot)) slot.Dispose();
    }
}
