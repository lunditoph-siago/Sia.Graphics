using System.Runtime.InteropServices;
using Sia.Shader.Layout;

namespace Sia.Graphics;

public abstract partial class GraphicsDevice<TBuffer, TCommands, TTexture>
{
    protected abstract TCommands BeginCommands();
    protected abstract void EncodeUpload(
        TCommands commands,
        TBuffer destination,
        ulong byteOffset,
        scoped ReadOnlySpan<byte> data);
    protected abstract void EncodeCopy(
        TCommands commands,
        TBuffer source,
        TBuffer destination,
        ulong byteCount,
        ulong sourceByteOffset,
        ulong destinationByteOffset,
        BufferUsage destinationUsage);
    protected virtual void PreparePass(TCommands commands) { }
    protected abstract void EncodeDispatch(TCommands commands, Grid groups);
    protected abstract void EncodeDispatchIndirect(
        TCommands commands,
        TBuffer groups,
        ulong byteOffset);
    protected abstract void EncodeDraw(TCommands commands, DrawRange draw);
    protected virtual IDisposable? EncodeEmptyPass(TCommands commands, in RenderTarget target)
        => target.Load == LoadOp.Load ? null : throw new NotSupportedException("Clear-only passes are unavailable.");
    protected virtual void EndPass(TCommands commands) { }
    protected abstract void SubmitCommands(TCommands commands);
    protected abstract void CloseCommands(TCommands commands);

    public IBatch Begin()
    {
        CheckIdle();
        if (IsLost) throw new DeviceLostException("Cannot record on a lost device.");
        _state = StreamState.Busy;
        try {
            var batch = new Batch(this, BeginCommands());
            _state = StreamState.Recording;
            return batch;
        }
        catch {
            _state = StreamState.Idle;
            throw;
        }
    }

    private sealed class Batch(
        GraphicsDevice<TBuffer, TCommands, TTexture> device,
        TCommands commands)
        : IBatch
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

        private void RecordStore(TextureOwner texture, in RenderTarget target)
        {
            if (texture.Chain != null) return;
            var range = target.Color.Range;
            var discard = target.Store == StoreOp.Discard;
            var current = Discarded(texture);
            if (discard == (current?.Contains(range) == true)) return;
            // Stage discards locally so abandoning the batch leaves the texture unchanged.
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
                chain.PrepareForRender(commands);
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

        public void Upload<T>(in Slice<BufferId, T> destination, scoped ReadOnlySpan<T> source)
            where T : unmanaged
        {
            CheckOpen();
            var view = destination.AsBytes();
            var data = MemoryMarshal.AsBytes(source);
            var owner = device.ValidateUpload(view, data);
            IsFaulted = true;
            device.EncodeUpload(commands, owner.Buffer, view.First, data);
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
            device.EncodeCopy(
                commands,
                from.Buffer,
                to.Buffer,
                byteCount: source.Length,
                sourceByteOffset: source.First,
                destinationByteOffset: target.First,
                destinationUsage: to.Desc.Usage);
            if (to.Desc.Usage.HasFlag(BufferUsage.Readback)) (_readbacks ??= []).Add(to);
            IsFaulted = false;
        }

        private readonly ref struct Recording
        {
            private readonly Batch _batch;

            public Recording(Batch batch)
            {
                batch.CheckOpen();
                batch._recording = true;
                _batch = batch;
            }

            public void Dispose()
            {
                _batch.JobHasCommands = false;
                _batch._recording = false;
            }
        }

        public void Dispatch<TArgs>(
            IComputePipeline<TArgs> pipeline,
            TArgs args,
            Grid groups,
            IBindingValidation? expected = null)
            where TArgs : struct, IBindings<BufferId, TextureId>
        {
            using var recording = new Recording(this);
            var encoder = new Encoder(device, this, commands, expected);
            encoder.Dispatch(pipeline, in args, groups);
        }

        public void DispatchIndirect<TArgs>(
            IComputePipeline<TArgs> pipeline,
            TArgs args,
            Slice<BufferId, uint> groups,
            IBindingValidation? expected = null)
            where TArgs : struct, IBindings<BufferId, TextureId>
        {
            using var recording = new Recording(this);
            var encoder = new Encoder(device, this, commands, expected);
            encoder.DispatchIndirect(pipeline, in args, groups);
        }

        public void Compute<TJob>(TJob job, IBindingValidation? expected = null)
            where TJob : struct, IComputeJob
        {
            using var recording = new Recording(this);
            try {
                var encoder = new Encoder(device, this, commands, expected);
                job.Record(ref encoder);
            }
            // A job that already emitted commands cannot be rolled back.
            catch when (JobHasCommands) {
                IsFaulted = true;
                throw;
            }
        }

        public void Render<TJob>(
            in RenderTarget target,
            in TJob job,
            IBindingValidation? expected = null)
            where TJob : struct, IRenderJob
        {
            using var recording = new Recording(this);
            var attachment = target;
            var color = device.ValidateTarget(in attachment);
            try {
                if (attachment.Load == LoadOp.Load && Discarded(color)?.Contains(attachment.Color.Range) == true)
                    throw new InvalidOperationException("Cannot load a discarded attachment.");
                Attach(color.Chain, attachment);
                var encoder = new Encoder(
                    device,
                    this,
                    commands,
                    expected,
                    attachment,
                    color);
                job.Record(ref encoder);
                if (IsFaulted) return;

                // Native passes may split between draws. Discard only after the last one.
                if (!JobHasCommands || attachment.Store == StoreOp.Discard) {
                    if (!JobHasCommands) expected?.Complete(s_EmptyLayout, attachment, 0);
                    var final = JobHasCommands ? attachment with { Load = LoadOp.Load } : attachment;
                    device.PreparePass(commands);
                    try {
                        Keep(device.EncodeEmptyPass(commands, final));
                    }
                    finally {
                        device.EndPass(commands);
                    }
                }
                RecordStore(color, attachment);
            }
            catch {
                IsFaulted = true;
                throw;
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
                _chain?.PrepareForPresent(commands);
                device.SubmitCommands(commands);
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
                device.CloseCommands(commands);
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
