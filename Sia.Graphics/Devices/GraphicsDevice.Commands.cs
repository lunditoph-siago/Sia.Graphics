using Sia.Shader.Artifacts;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Sia.Shader.Layout;

namespace Sia.Graphics;

public delegate void ComputeBinding<TCommands, TArgs>(TCommands commands, in TArgs args);
public delegate void RenderBinding<TCommands, TArgs>(TCommands commands, in RenderTarget target, in TArgs args);

public abstract partial class GraphicsDevice<TBuffer, TCommands, TTexture>
{
    private readonly Dictionary<int, IPipelineStorage> _pipelines = [];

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

    /// <summary>Bind native state before each dispatch. Native resources remain owned by the caller.</summary>
    public IPipelineOwner<ComputePipeline<TArgs>> BindCompute<TArgs>(WorkgroupSize group,
        ComputeBinding<TCommands, TArgs> bind, ComputeBinding<TCommands, TArgs>? end = null)
        where TArgs : struct, IBindings<BufferId, TextureId>
    {
        CheckIdle();
        ArgumentNullException.ThrowIfNull(bind);
        if (group.X == 0 || group.Y == 0 || group.Z == 0)
            throw new ArgumentOutOfRangeException(nameof(group));
        var id = new PipelineId(Id, checked(++_nextSlot), 1);
        var pipeline = new ComputePipeline<TArgs>(id, TArgs.Layout.Id, group);
        return Register(id, pipeline, bind, end);
    }

    /// <summary>Bind the native attachment and pipeline for one draw. End the pass in the matching callback.</summary>
    public IPipelineOwner<RenderPipeline<TArgs>> BindRender<TArgs>(Format color,
        RenderBinding<TCommands, TArgs> bind, RenderBinding<TCommands, TArgs>? end = null)
        where TArgs : struct, IBindings<BufferId, TextureId>
    {
        CheckIdle();
        ArgumentNullException.ThrowIfNull(bind);
        if (!Enum.IsDefined(color) || color == Format.Depth32Float)
            throw new ArgumentOutOfRangeException(nameof(color));
        var id = new PipelineId(Id, checked(++_nextSlot), 1);
        var pipeline = new RenderPipeline<TArgs>(id, TArgs.Layout.Id, color);
        return Register(id, pipeline, bind, end);
    }

    private IPipelineOwner<T> Register<T, TBind>(PipelineId id, T pipeline, TBind bind, TBind? end)
        where T : struct
        where TBind : Delegate
    {
        var owner = new PipelineOwner<T>(this, id, pipeline, null, null, bind, end);
        _pipelines.Add(id.Slot, owner);
        return owner;
    }

    private interface IPipelineStorage
    {
        public void Release();
    }

    private sealed class PipelineOwner<T>(GraphicsDevice<TBuffer, TCommands, TTexture> device,
        PipelineId id, T pipeline, ShaderArtifact? artifact, NativePipeline? native,
        Delegate? bind = null, Delegate? end = null) : IPipelineOwner<T>, IPipelineStorage
        where T : struct
    {
        public T Pipeline => pipeline;
        public Delegate? Bind => bind;
        public Delegate? End => end;
        public NativePipeline? Native => native;
        public ReadOnlyMemory<PhysicalBinding> Bindings { get; } = artifact?.Bindings ?? default;
        // The device serializes recording. Native encoders copy all borrowed data before Bind returns.
        public BoundResource[] Resources { get; } = artifact == null ? [] : new BoundResource[artifact.Bindings.Length];

        public void Release() => native?.Dispose();

        public void Dispose()
        {
            if (device._disposed || !device._pipelines.ContainsKey(id.Slot)) return;
            device.CheckIdle();
            device._pipelines.Remove(id.Slot);
            if (native != null) device.Retire(Release);
        }
    }

    public IBatch Begin()
    {
        CheckIdle();
        if (IsLost) throw new DeviceLostException("Cannot record on a lost device.");
        _busy = true;
        try {
            return new Batch(this, BeginCore());
        }
        catch {
            _busy = false;
            throw;
        }
    }

    private sealed class Batch(GraphicsDevice<TBuffer, TCommands, TTexture> device, TCommands commands)
        : IBatch, ICopyBatch, IComputeBatch, IRenderBatch
    {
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
        public bool Failed { get; set; }
        public bool Recorded { get; set; }
        private bool _recording;

        private void CheckOpen()
        {
            ObjectDisposedException.ThrowIf(_ended, this);
            if (Failed || _recording)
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
            Failed = true;
            device.UploadCore(commands, owner.Buffer, view.First, data);
            Failed = false;
        }

        public void Copy(in Slice<BufferId, byte> source, in Slice<BufferId, byte> target)
        {
            CheckOpen();
            var from = device.Validate(source, BufferUsage.CopySrc);
            var to = device.Validate(target, BufferUsage.CopyDst);
            if (source.Length != target.Length || source.Id == target.Id)
                throw new ArgumentException("Copy needs distinct buffers and equal byte counts.");
            Failed = true;
            device.CopyCore(commands, from.Buffer, to.Buffer, source.Length, source.First, target.First, to.Desc.Usage);
            if (to.Desc.Usage.HasFlag(BufferUsage.Readback)) (_readbacks ??= []).Add(to);
            Failed = false;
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
            catch when (Recorded) {
                Failed = true;
                throw;
            }
            finally {
                Recorded = false;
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
                if (Failed) return;

                // Draws may need separate native passes for barriers and buffer snapshots.
                // Keep bind callbacks synchronous and discard only after the last draw.
                if (!Recorded || target.Store == StoreOp.Discard) {
                    if (!Recorded) expected?.Complete(ShaderLayout.Create([]), target, 0);
                    var final = Recorded ? target with { Load = LoadOp.Load } : target;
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
                Failed = true;
                throw;
            }
            finally {
                Recorded = false;
                _recording = false;
            }
        }

        public Ticket Submit(ReadOnlySpan<Ticket> waits = default)
        {
            CheckOpen();
            // The one native queue serializes all prior submissions from this device.
            foreach (var wait in waits) device.ValidateTicket(wait);
            _ended = true;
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
            Close();
        }

        private void Close()
        {
            try {
                device.EndCore(commands);
            }
            finally {
                device._busy = false;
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

    private readonly ref struct Encoder(Batch batch, GraphicsDevice<TBuffer, TCommands, TTexture> device,
        TCommands commands, RenderTarget target, IBindingValidation? expected, TextureOwner? color = null) : IComputeCommands, IRenderCommands
    {
        private BoundResource[] Prepare<T, TArgs>(PipelineOwner<T> entry, in TArgs args, RenderTarget? attachment,
            BufferId indirect = default)
            where T : struct
            where TArgs : struct, IBindings<BufferId, TextureId>
        {
            var map = entry.Bindings;
            var values = entry.Resources;
            device.ValidateBindings(in args, expected, attachment, values, batch, indirect);
            for (var i = 0; i < values.Length; i++) {
                if (values[i].Info.Kind != BindingKind.StorageBuffer) continue;
                if (values[i].Buffer.Length < map.Span[i].MinimumSize ||
                    values[i].Buffer.Length > device.ShaderLimits.MaxStorageBufferBindingSize)
                    throw new ArgumentException($"Storage size is out of range at slot {values[i].Info.Slot.Index}.");
            }
            return values;
        }

        public void Dispatch<TArgs>(ComputePipeline<TArgs> pipeline, in TArgs args, Grid groups)
            where TArgs : struct, IBindings<BufferId, TextureId>
            => RecordDispatch(pipeline, in args, groups, null, 0);

        public void DispatchIndirect<TArgs>(ComputePipeline<TArgs> pipeline, in TArgs args, Slice<BufferId, uint> groups)
            where TArgs : struct, IBindings<BufferId, TextureId>
        {
            if (groups.Length != 3)
                throw new ArgumentException("Expected three workgroup counts.", nameof(groups));
            var bytes = groups.AsBytes();
            var indirect = device.Validate(bytes, BufferUsage.Indirect);
            RecordDispatch(pipeline, in args, default, indirect, bytes.First);
        }

        private void RecordDispatch<TArgs>(ComputePipeline<TArgs> pipeline, in TArgs args, Grid groups,
            BufferOwner? indirect, ulong byteOffset)
            where TArgs : struct, IBindings<BufferId, TextureId>
        {
            if (!device._pipelines.TryGetValue(pipeline.Id.Slot, out var owner)
                || owner is not PipelineOwner<ComputePipeline<TArgs>> entry
                || entry.Pipeline != pipeline)
                throw new ArgumentException("Unknown compute pipeline.", nameof(pipeline));
            if (indirect == null) {
                var limits = device.Limits;
                if (groups.X > limits.MaxGroupsX || groups.Y > limits.MaxGroupsY || groups.Z > limits.MaxGroupsZ)
                    throw new ArgumentOutOfRangeException(nameof(groups));
                if (groups.X == 0 || groups.Y == 0 || groups.Z == 0) return;
            }
            var resources = Prepare(entry, in args, null, indirect?.Id ?? default);
            if (batch.Failed) throw new InvalidOperationException("The batch already failed.");
            // A job may catch a binder exception. Never submit the partially recorded commands.
            batch.Recorded = true;
            batch.Failed = true;
            device.PrepareCore(commands);
            try {
                if (entry.Native is { } native) batch.Keep(native.Bind(commands, resources, null));
                else ((ComputeBinding<TCommands, TArgs>)entry.Bind!)(commands, in args);
                try {
                    if (indirect == null) device.DispatchCore(commands, groups);
                    else device.DispatchIndirectCore(commands, indirect.Buffer, byteOffset);
                }
                finally {
                    entry.Native?.End(commands);
                    (entry.End as ComputeBinding<TCommands, TArgs>)?.Invoke(commands, in args);
                }
            }
            finally {
                device.FinishPassCore(commands);
            }
            batch.Failed = false;
        }

        public void Draw<TArgs>(RenderPipeline<TArgs> pipeline, in TArgs args, DrawRange draw)
            where TArgs : struct, IBindings<BufferId, TextureId>
        {
            if (!device._pipelines.TryGetValue(pipeline.Id.Slot, out var owner)
                || owner is not PipelineOwner<RenderPipeline<TArgs>> entry
                || entry.Pipeline != pipeline || color == null || color.Desc.Format != pipeline.Color)
                throw new ArgumentException("Unknown or incompatible render pipeline.", nameof(pipeline));
            var resources = Prepare(entry, in args, target);
            if (batch.Failed) throw new InvalidOperationException("The batch already failed.");
            // A job may catch a binder exception. Never submit the partially recorded commands.
            batch.Failed = true;
            var attachment = target with { Load = batch.Recorded ? LoadOp.Load : target.Load, Store = StoreOp.Store };
            batch.Recorded = true;
            device.PrepareCore(commands);
            try {
                if (entry.Native is { } native) batch.Keep(native.Bind(commands, resources, attachment));
                else ((RenderBinding<TCommands, TArgs>)entry.Bind!)(commands, in attachment, in args);
                try {
                    device.DrawCore(commands, draw);
                }
                finally {
                    entry.Native?.End(commands);
                    (entry.End as RenderBinding<TCommands, TArgs>)?.Invoke(commands, in attachment, in args);
                }
            }
            finally {
                device.FinishPassCore(commands);
            }
            batch.Failed = false;
        }
    }
}
