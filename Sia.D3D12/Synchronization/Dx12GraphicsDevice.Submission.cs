using Sia.Graphics;
using Commands = Sia.D3D12.ComPtr<Sia.D3D12.Native.ID3D12GraphicsCommandList>;

namespace Sia.D3D12;

public sealed partial class Dx12GraphicsDevice
{
    private const int k_FrameCount = 3;
    private readonly Queue<Submission> _inFlight = new(k_FrameCount);
    private EventWaitHandle? _capacity;
    private Submission? _recording;
    private Task _completion = Task.CompletedTask;
    private ulong _value;
    private volatile bool _quarantined;

    private sealed partial class Submission : IDisposable
    {
        private readonly Dx12GraphicsDevice _device;
        private readonly ComPtr<ID3D12CommandAllocator> _allocator;
        public Commands Commands { get; }
        public ulong Point { get; set; }

        public Submission(Dx12GraphicsDevice device)
        {
            _device = device;
            _allocator = Dx12.CreateCommandAllocator(device.Device);
            try {
                Commands = Dx12.CreateCommandList(device.Device, _allocator);
            }
            catch {
                _allocator.Dispose();
                throw;
            }
        }

        public void Reset()
        {
            Dx12.Reset(_allocator);
            Dx12.Reset(Commands, _allocator);
            ResetResources();
        }

        public void Dispose()
        {
            Commands.Dispose();
            _allocator.Dispose();
            DisposeResources();
        }
    }

    protected override Commands BeginCommands()
    {
        try {
            var completed = _inFlight.Count == 0 ? 0 : Dx12.GetCompletedValue(_fence);
            if (_inFlight.TryPeek(out var oldest) && (_inFlight.Count == k_FrameCount || completed >= oldest.Point)) {
                if (completed < oldest.Point) WaitForSlot(oldest.Point);
                _recording = _inFlight.Dequeue();
                _recording.Reset();
            }
            else _recording = new Submission(this);
            return _recording.Commands;
        }
        catch (Exception error) {
            _recording?.Dispose();
            _recording = null;
            if (DeviceRemoved(error)) throw new DeviceLostException("D3D12 device lost while beginning a command list.", error);
            throw;
        }
    }

    private void WaitForSlot(ulong point)
    {
        // Ticket callbacks must not consume the signal that releases this slot.
        var signal = _capacity ??= new EventWaitHandle(false, EventResetMode.AutoReset);
        Dx12.SetEventOnCompletion(_fence, point, signal);
        do {
            signal.WaitOne();
        } while (Dx12.GetCompletedValue(_fence) < point);
    }

    protected override void SubmitCommands(Commands commands)
    {
        try {
            Dx12.Close(commands);
            var point = checked(++_value);
            Dx12.ExecuteCommandList(_queue, commands);
            // Once Execute succeeds, a failed Signal cannot undo the submission.
            _recording!.Point = point;
            _inFlight.Enqueue(_recording);
            _recording = null;
            _completion = SignalCompletion(point);
        }
        catch (Exception error) when (DeviceRemoved(error)) {
            throw new DeviceLostException("D3D12 device lost while submitting a command list.", error);
        }
    }

    protected override void CloseCommands(Commands commands)
    {
        // Destroy abandoned command lists before releasing their allocator.
        _recording?.Dispose();
        _recording = null;
    }

    protected override Task CaptureQueueCompletion() => _completion;

    private Task SignalCompletion(ulong point)
    {
        try {
            Dx12.EnqueueSignal(_queue, _fence, point);
        }
        catch (Exception error) when (!DeviceRemoved(error)) {
            // Signal can fail after Execute. Fence the queue before reusing the allocator.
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

    private async Task QuarantineAsync(ulong point, Exception cause, bool signalPending)
    {
        // Keep leases pending until the fence signals or the device is removed.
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
            // Event registration can fail while descriptors are still in use.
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
        // The render ticket precedes the flip. Drain both before releasing the back buffers.
        var point = checked(++_value);
        Dx12.EnqueueSignal(_queue, _fence, point);
        Dx12.Wait(_fence, point);
        while (_inFlight.TryDequeue(out var slot)) slot.Dispose();
    }
}
