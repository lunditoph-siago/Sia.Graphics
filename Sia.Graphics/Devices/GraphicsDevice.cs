using System.Runtime.InteropServices;

namespace Sia.Graphics;

/// <summary>The portable buffer and submission capabilities of a graphics device.</summary>
public interface IGraphicsDevice : IBufferDevice, ITransferDevice, ITextureDevice, IPipelineDevice;

/// <summary>
/// A single recording stream. Serialize device operations and finish reads before disposal.
/// Backends own native allocation and encoding. One submitted batch produces one ticket.
/// </summary>
public abstract partial class GraphicsDevice<TBuffer, TCommands, TTexture> : IGraphicsDevice, IQueue
{
    private readonly Dictionary<int, BufferOwner> _buffers = [];
    private int _nextSlot;
    private ulong _submitted;
    private bool _needsCompletion;
    private readonly Dictionary<ulong, Task> _pending = [];
    private enum StreamState { Idle, Recording, Busy }
    private StreamState _state;
    private bool _disposed;
    private Task? _closing;

    public DeviceId Id { get; } = DeviceId.Create();
    public abstract Limits Limits { get; }
    public virtual bool IsLost => false;
    public IQueue Queue => this;
    DeviceId IQueue.Device => Id;

    protected abstract TBuffer CreateBufferCore(in BufferDesc desc);
    protected abstract void DestroyBufferCore(TBuffer buffer);
    protected abstract void UploadCore(TBuffer buffer, ulong byteOffset, scoped ReadOnlySpan<byte> data);
    protected abstract ValueTask ReadCoreAsync<T>(TBuffer buffer, ulong byteOffset, Memory<T> data, CancellationToken cancellation) where T : unmanaged;
    protected abstract void DisposeCore();

    /// <summary>Track the last submission. A synchronous failure is retried before reusing the queue.</summary>
    protected virtual Task CompletionCore() => Task.CompletedTask;
    /// <summary>Poll earlier submissions without disturbing a batch currently being recorded.</summary>
    protected virtual void PollCore() { }
    protected virtual Task WaitCoreAsync(Task completion, CancellationToken cancellation)
        => completion.WaitAsync(cancellation);

    public IBufferOwner CreateBuffer(in BufferDesc desc)
    {
        CheckIdle();
        const BufferUsage valid = BufferUsage.Storage | BufferUsage.CopySrc | BufferUsage.CopyDst
            | BufferUsage.Readback | BufferUsage.Indirect;
        if (desc.Usage == 0 || (desc.Usage & ~valid) != 0 ||
            (desc.Usage.HasFlag(BufferUsage.Readback) && desc.Usage != (BufferUsage.Readback | BufferUsage.CopyDst)))
            throw new ArgumentException("Readback buffers require CopyDst alone. Other buffers require a supported GPU usage.", nameof(desc));
        if (desc.ByteLength == 0 || desc.ByteLength > Limits.MaxBufferBytes || desc.ByteLength % 4 != 0)
            throw new ArgumentOutOfRangeException(nameof(desc));

        var id = new BufferId(Id, checked(++_nextSlot), 1);
        var buffer = CreateBufferCore(in desc);
        try {
            var owner = new BufferOwner(this, id, desc, buffer);
            _buffers.Add(id.Slot, owner);
            return owner;
        }
        catch {
            DestroyBufferCore(buffer);
            throw;
        }
    }

    /// <summary>Borrows the native buffer for pipeline binding. Its owner retains lifetime responsibility.</summary>
    public TBuffer GetBuffer(BufferId id) => Resolve(id).Buffer;

    private BufferOwner Resolve(BufferId id)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (id.Device != Id || !_buffers.TryGetValue(id.Slot, out var owner) || id != owner.Id)
            throw new ArgumentException("The buffer is stale or belongs to a different device.", nameof(id));
        return owner;
    }

    private BufferOwner Validate(in Slice<BufferId, byte> view, BufferUsage usage)
    {
        var owner = Resolve(view.Id);
        if ((owner.Desc.Usage & usage) != usage)
            throw new ArgumentException($"Buffer lacks {usage} usage.", nameof(view));
        if (view.Length == 0 || (view.Length | view.First) % 4 != 0 ||
            view.First > owner.Desc.ByteLength || view.Length > owner.Desc.ByteLength - view.First)
            throw new ArgumentOutOfRangeException(nameof(view), "Expected a non-empty, four-byte aligned range inside the buffer.");
        return owner;
    }

    private BufferOwner ValidateUpload(in Slice<BufferId, byte> destination, scoped ReadOnlySpan<byte> source)
    {
        if (IsLost) throw new DeviceLostException("Cannot upload to a lost device.");
        var owner = Validate(destination, BufferUsage.CopyDst);
        if (owner.Desc.Usage.HasFlag(BufferUsage.Readback) || (ulong)source.Length != destination.Length)
            throw new ArgumentException("Upload needs a GPU destination of the same length as the source.", nameof(destination));
        return owner;
    }

    public Ticket Upload<T>(in Slice<BufferId, T> destination, scoped ReadOnlySpan<T> source)
        where T : unmanaged
    {
        CheckIdle();
        var view = destination.AsBytes();
        var data = MemoryMarshal.AsBytes(source);
        var owner = ValidateUpload(view, data);
        var ticket = NextTicket();
        UploadCore(owner.Buffer, view.First, data);
        TrackSubmission(ticket);
        return ticket;
    }

    public async ValueTask ReadAsync<T>(Slice<BufferId, T> source, Memory<T> destination,
        Ticket ready, CancellationToken cancellation = default)
        where T : unmanaged
    {
        CheckIdle();
        var view = source.AsBytes();
        var owner = Validate(view, BufferUsage.Readback);
        if (ready.Value < owner.LastWrite)
            throw new ArgumentException("The readback buffer has a newer write.", nameof(ready));
        if ((ulong)destination.Length != source.Length)
            throw new ArgumentException("Readback length mismatch.", nameof(destination));
        _state = StreamState.Busy;
        try {
            // Browser GPU objects belong to the JavaScript realm that created them.
            await WaitForTicketAsync(ready, cancellation).ConfigureAwait(OperatingSystem.IsBrowser());
            await ReadCoreAsync(owner.Buffer, view.First, destination, cancellation).ConfigureAwait(OperatingSystem.IsBrowser());
        }
        finally {
            _state = StreamState.Idle;
        }
    }

    private Ticket NextTicket() => new(Id, 0, checked(_submitted + 1));

    // The queue has already accepted the work. If notification registration
    // fails, keep every lease until the same queue point can be tracked.
    private void TrackSubmission(Ticket ticket)
    {
        _submitted = ticket.Value;
        _needsCompletion = true;
        var state = _state;
        _state = StreamState.Busy;
        Task completion;
        try {
            completion = CompletionCore();
        }
        finally {
            _state = state;
        }
        if (_pending.Count != 0) {
            foreach (var (value, task) in _pending) {
                if (task.IsCompletedSuccessfully) _pending.Remove(value);
            }
        }
        if (!completion.IsCompletedSuccessfully) _pending.Add(ticket.Value, completion);
        _needsCompletion = false;
    }

    private void ValidateTicket(Ticket ticket)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (ticket.Device != Id || ticket.Queue != 0 || ticket.Value == 0 || ticket.Value > _submitted)
            throw new ArgumentException("Unknown submission for this queue.", nameof(ticket));
    }

    public bool IsComplete(Ticket ticket)
    {
        ValidateTicket(ticket);
        if (_needsCompletion && ticket.Value == _submitted) return false;
        if (!_pending.TryGetValue(ticket.Value, out var completion) || completion.IsCompleted) return true;
        // An explicit wait or read may already be polling on a worker.
        if (_state != StreamState.Busy) PollCore();
        return completion.IsCompleted;
    }

    public async ValueTask WaitAsync(Ticket ticket, CancellationToken cancellation = default)
    {
        CheckIdle();
        _state = StreamState.Busy;
        try {
            await WaitForTicketAsync(ticket, cancellation).ConfigureAwait(OperatingSystem.IsBrowser());
        }
        finally {
            _state = StreamState.Idle;
        }
    }

    private ValueTask WaitForTicketAsync(Ticket ticket, CancellationToken cancellation)
    {
        ValidateTicket(ticket);
        cancellation.ThrowIfCancellationRequested();
        return _pending.TryGetValue(ticket.Value, out var task)
            ? new(WaitCoreAsync(task, cancellation))
            : ValueTask.CompletedTask;
    }

    private void CheckAvailable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_state != StreamState.Idle)
            throw new InvalidOperationException("Finish the current batch, read or wait before using the device.");
    }

    protected void CheckIdle()
    {
        CheckAvailable();
        if (_needsCompletion) TrackSubmission(new Ticket(Id, 0, _submitted));
        Collect();
    }

    public ValueTask DisposeAsync()
    {
        if (Volatile.Read(ref _closing) is { } active) return new(active);
        var close = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (Interlocked.CompareExchange(ref _closing, close.Task, null) is { } other) return new(other);
        _ = CloseAsync(close);
        return new(close.Task);
    }

    private async Task CloseAsync(TaskCompletionSource close)
    {
        var release = false;
        try {
            if (!_disposed) {
                CheckAvailable();
                if (_surfaceCount != 0)
                    throw new InvalidOperationException("Dispose swap chains and surfaces before disposing the device.");
                _disposed = true;
            }
            else if (_pending.Values.Any(static task => task.IsFaulted || task.IsCanceled))
                _needsCompletion = true;

            if (_needsCompletion) {
                // A failed notification cannot be awaited again. A new marker on the
                // same ordered queue covers every earlier submission.
                var marker = CompletionCore();
                _pending.Clear();
                _pending.Add(_submitted, marker);
                _needsCompletion = false;
            }

            var pending = Task.WhenAll(_pending.Values);
            try {
                if (!pending.IsCompletedSuccessfully)
                    await WaitCoreAsync(pending, default).ConfigureAwait(OperatingSystem.IsBrowser());
            }
            finally {
                // A failed wait can leave submissions in flight. Keep the stream sealed
                // and all leases intact until a later DisposeAsync can finish the wait.
                release = pending.IsCompletedSuccessfully
                    || (IsLost && _pending.Values.All(static task => task.IsCompleted));
                if (release) ReleaseResources();
            }
            close.SetResult();
        }
        catch (Exception error) {
            Volatile.Write(ref _closing, release ? Task.CompletedTask : null);
            close.SetException(error);
        }
    }

    private void ReleaseResources()
    {
        try {
            _pending.Clear();
            foreach (var owner in _buffers.Values)
                DestroyBufferCore(owner.Buffer);
            _buffers.Clear();
            foreach (var owner in _textures.Values) {
                owner.Discarded = null;
                DestroyTextureCore(owner.Texture);
            }
            _textures.Clear();
            foreach (var owner in _pipelines.Values) owner.Release();
            _pipelines.Clear();
            Collect();
        }
        finally {
            DisposeCore();
        }
    }

    private sealed class BufferOwner(GraphicsDevice<TBuffer, TCommands, TTexture> device,
        BufferId id, BufferDesc desc, TBuffer buffer) : IBufferOwner
    {
        public BufferId Id => id;
        public BufferDesc Desc => desc;
        public TBuffer Buffer => buffer;
        public ulong LastWrite { get; set; }

        public void Dispose()
        {
            if (device._disposed || !device._buffers.ContainsKey(id.Slot)) return;
            device.CheckIdle();
            device._buffers.Remove(id.Slot);
            device.Retire(() => device.DestroyBufferCore(buffer));
        }
    }
}
