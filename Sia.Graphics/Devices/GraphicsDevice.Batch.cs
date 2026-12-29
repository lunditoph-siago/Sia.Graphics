using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Sia.Shader.Layout;

namespace Sia.Graphics;

public abstract partial class GraphicsDevice<TBuffer, TCommands, TTexture>
{
    protected abstract TCommands BeginCore();
    protected abstract void UploadCore(TCommands commands, TBuffer destination, ulong byteOffset, scoped ReadOnlySpan<byte> data);
    protected abstract void CopyCore(TCommands commands, TBuffer source, TBuffer destination,
        ulong byteCount, ulong sourceByteOffset, ulong destinationByteOffset, BufferUsage destinationUsage);
    protected virtual void PrepareCore(TCommands commands) { }
    protected abstract void DispatchCore(TCommands commands, Grid groups);
    protected abstract void DispatchIndirectCore(TCommands commands, TBuffer groups, ulong byteOffset);
    protected abstract void DrawCore(TCommands commands, DrawRange draw);
    /// <summary>Apply attachment operations without a draw, including a final discard.</summary>
    protected virtual IDisposable? RenderEmptyCore(TCommands commands, in RenderTarget target)
        => target.Load == LoadOp.Load ? null : throw new NotSupportedException("Clear-only passes are unavailable.");
    protected virtual void FinishPassCore(TCommands commands) { }
    protected abstract void SubmitCore(TCommands commands);
    protected abstract void EndCore(TCommands commands);

    public IBatch Begin()
    {
        CheckIdle();
        if (IsLost) throw new DeviceLostException("Cannot record on a lost device.");
        _state = StreamState.Busy;
        try {
            var batch = new Batch(this, BeginCore());
            _state = StreamState.Recording;
            return batch;
        }
        catch {
            _state = StreamState.Idle;
            throw;
        }
    }

    private sealed class Batch(GraphicsDevice<TBuffer, TCommands, TTexture> device, TCommands commands)
        : IBatch, ICopyBatch, IComputeBatch, IRenderBatch
    {
        private static readonly ShaderLayout s_EmptyLayout = ShaderLayout.Create([]);
        private bool _ended;
        private bool _submitted;
        private SwapChainBase? _chain;
        private bool _stored;
        private List<IDisposable>? _transients;
        private List<BufferOwner>? _readbacks;
        private Dictionary<TextureOwner, HashSet<Subresources>>? _discarded;

        private HashSet<Subresources>? Discarded(TextureOwner texture)
            => _discarded?.GetValueOrDefault(texture) ?? texture.Discarded;

        public void CheckSample(TextureOwner texture, in Subresources view)
        {
            if (texture.Chain is { } chain && (chain != _chain || !_stored))
                throw new InvalidOperationException("Render and store the frame before sampling it.");
            if (Discarded(texture) is not { } discarded) return;
            foreach (var color in discarded) {
                if (SamplesAttachment(view, color))
                    throw new InvalidOperationException("Cannot sample a discarded attachment.");
            }
        }

        // Copy only on the first change. An abandoned batch leaves the texture untouched.
        private void RecordStore(TextureOwner texture, in RenderTarget target)
        {
            if (texture.Chain != null) return;
            var range = target.Color.Range;
            var discard = target.Store == StoreOp.Discard;
            var current = Discarded(texture);
            if (discard == (current?.Contains(range) == true)) return;
            _discarded ??= [];
            if (!_discarded.TryGetValue(texture, out var changes)) {
                changes = current == null ? [] : new(current);
                _discarded.Add(texture, changes);
            }
            if (discard) changes.Add(range);
            else changes.Remove(range);
        }

        private void Attach(SwapChainBase? chain, in RenderTarget target)
        {
            if (chain == null) return;
            if (_chain != null && _chain != chain)
                throw new InvalidOperationException("Only one presentation image can be written per batch.");
            if (!_stored && target.Load == LoadOp.Load)
                throw new InvalidOperationException("Clear the frame before loading its contents.");
            if (_chain == null) {
                _chain = chain;
                chain.BeginRenderCore(commands);
            }
            _stored = target.Store == StoreOp.Store;
        }

        public void Keep(IDisposable? item)
        {
            if (item != null) (_transients ??= []).Add(item);
        }
        public bool IsFaulted { get; set; }
        public bool JobHasCommands { get; set; }
        private bool _recording;

        private void CheckOpen()
        {
            ObjectDisposedException.ThrowIf(_ended, this);
            if (IsFaulted || _recording)
                throw new InvalidOperationException("The batch failed or a command is already recording.");
        }

        public bool TryCopy([NotNullWhen(true)] out ICopyBatch? copy)
        {
            CheckOpen();
            copy = this;
            return true;
        }

        public bool TryCompute([NotNullWhen(true)] out IComputeBatch? compute, IBindingValidation? expected = null)
        {
            CheckOpen();
            compute = expected is null ? this : new CheckedCompute(this, expected);
            return true;
        }

        public bool TryRender([NotNullWhen(true)] out IRenderBatch? render, IBindingValidation? expected = null)
        {
            CheckOpen();
            render = expected is null ? this : new CheckedRender(this, expected);
            return true;
        }

        public void Upload<T>(in Slice<BufferId, T> destination, scoped ReadOnlySpan<T> source)
            where T : unmanaged
        {
            CheckOpen();
            var view = destination.AsBytes();
            var data = MemoryMarshal.AsBytes(source);
            var owner = device.ValidateUpload(view, data);
            IsFaulted = true;
            device.UploadCore(commands, owner.Buffer, view.First, data);
            IsFaulted = false;
        }

        public void Copy(in Slice<BufferId, byte> source, in Slice<BufferId, byte> target)
        {
            CheckOpen();
            var from = device.Validate(source, BufferUsage.CopySrc);
            var to = device.Validate(target, BufferUsage.CopyDst);
            if (source.Length != target.Length || source.Id == target.Id)
                throw new ArgumentException("Copy needs distinct buffers and equal byte counts.");
            IsFaulted = true;
            device.CopyCore(commands, from.Buffer, to.Buffer, source.Length, source.First, target.First, to.Desc.Usage);
            if (to.Desc.Usage.HasFlag(BufferUsage.Readback)) (_readbacks ??= []).Add(to);
            IsFaulted = false;
        }

        private sealed class CheckedCompute(Batch batch, IBindingValidation expected) : IComputeBatch
        {
            public void Compute<TJob>(in TJob job) where TJob : struct, IComputeJob
                => batch.Compute(in job, expected);
        }

        private sealed class CheckedRender(Batch batch, IBindingValidation expected) : IRenderBatch
        {
            public void Render<TJob>(in RenderTarget target, in TJob job) where TJob : struct, IRenderJob
                => batch.Render(in target, in job, expected);
        }

        public void Compute<TJob>(in TJob job) where TJob : struct, IComputeJob
            => Compute(in job, null);

        private void Compute<TJob>(in TJob job, IBindingValidation? expected)
            where TJob : struct, IComputeJob
        {
            CheckOpen();
            _recording = true;
            try {
                var encoder = new Encoder(this, device, commands, default, expected);
                job.Record(ref encoder);
            }
            // Validation before the first dispatch leaves prior jobs intact.
            // A job that already emitted commands cannot be rolled back.
            catch when (JobHasCommands) {
                IsFaulted = true;
                throw;
            }
            finally {
                JobHasCommands = false;
                _recording = false;
            }
        }

        public void Render<TJob>(in RenderTarget target, in TJob job) where TJob : struct, IRenderJob
            => Render(in target, in job, null);

        private void Render<TJob>(in RenderTarget target, in TJob job, IBindingValidation? expected)
            where TJob : struct, IRenderJob
        {
            CheckOpen();
            var color = device.ValidateTarget(in target);
            _recording = true;
            try {
                if (target.Load == LoadOp.Load && Discarded(color)?.Contains(target.Color.Range) == true)
                    throw new InvalidOperationException("Cannot load a discarded attachment.");
                Attach(color.Chain, target);
                var encoder = new Encoder(this, device, commands, target, expected, color);
                job.Record(ref encoder);
                if (IsFaulted) return;

                // Draws may need separate native passes for barriers and buffer snapshots.
                // Keep bind callbacks synchronous and discard only after the last draw.
                if (!JobHasCommands || target.Store == StoreOp.Discard) {
                    if (!JobHasCommands) expected?.Complete(s_EmptyLayout, target, 0);
                    var final = JobHasCommands ? target with { Load = LoadOp.Load } : target;
                    device.PrepareCore(commands);
                    try {
                        Keep(device.RenderEmptyCore(commands, final));
                    }
                    finally {
                        device.FinishPassCore(commands);
                    }
                }
                RecordStore(color, target);
            }
            catch {
                IsFaulted = true;
                throw;
            }
            finally {
                JobHasCommands = false;
                _recording = false;
            }
        }

        public Ticket Submit(ReadOnlySpan<Ticket> waits = default)
        {
            CheckOpen();
            // The one native queue serializes all prior submissions from this device.
            foreach (var wait in waits) device.ValidateTicket(wait);
            _ended = true;
            device._state = StreamState.Busy;
            try {
                if (_chain != null && !_stored)
                    throw new InvalidOperationException("Store the final color attachment before presentation.");
                var ticket = device.NextTicket();
                _chain?.BeforeSubmitCore(commands);
                device.SubmitCore(commands);
                _submitted = true;
                try {
                    if (_discarded != null) {
                        foreach (var (texture, discarded) in _discarded)
                            texture.Discarded = discarded.Count == 0 ? null : discarded;
                    }
                    if (_readbacks != null)
                        foreach (var owner in _readbacks) owner.LastWrite = ticket.Value;
                    _chain?.OnSubmitted(ticket);
                }
                finally {
                    device.TrackSubmission(ticket);
                }
                return ticket;
            }
            finally {
                Close();
            }
        }

        public void Dispose()
        {
            if (_ended) return;
            if (_recording) throw new InvalidOperationException("Cannot dispose during recording.");
            _ended = true;
            device._state = StreamState.Busy;
            Close();
        }

        private void Close()
        {
            try {
                device.EndCore(commands);
            }
            finally {
                device._state = StreamState.Idle;
                _discarded = null;
                if (_transients != null) {
                    foreach (var item in _transients) {
                        if (_submitted) device.Retire(item.Dispose);
                        else item.Dispose();
                    }
                }
            }
        }
    }
}
