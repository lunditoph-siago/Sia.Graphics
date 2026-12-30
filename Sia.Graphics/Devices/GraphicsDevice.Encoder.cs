using Sia.Shader.Layout;

namespace Sia.Graphics;

public abstract partial class GraphicsDevice<TBuffer, TCommands, TTexture>
{
    private readonly ref struct Encoder(
        GraphicsDevice<TBuffer, TCommands, TTexture> device,
        Batch batch,
        TCommands commands,
        IBindingValidation? expected,
        RenderTarget target = default,
        TextureOwner? color = null)
        : IComputeCommands, IRenderCommands
    {
        private BoundResource[] Prepare<TArgs>(
            Pipeline entry,
            in TArgs args,
            RenderTarget? attachment = null,
            BufferId indirect = default)
            where TArgs : struct, IBindings<BufferId, TextureId>
        {
            var map = entry.Bindings;
            var values = entry.Resources;
            device.ValidateBindings(
                batch,
                entry.Layout,
                in args,
                expected,
                attachment,
                indirect,
                values);
            for (var i = 0; i < values.Length; i++) {
                if (values[i].Info.Kind != BindingKind.StorageBuffer) continue;
                if (values[i].Buffer.Length < map.Span[i].MinimumSize ||
                    values[i].Buffer.Length > device.ShaderLimits.MaxStorageBufferBindingSize)
                    throw new ArgumentException($"Storage size is out of range at slot {values[i].Info.Slot.Index}.");
            }
            return values;
        }

        public void Dispatch<TArgs>(
            IComputePipeline<TArgs> pipeline,
            in TArgs args,
            Grid groups)
            where TArgs : struct, IBindings<BufferId, TextureId>
            => RecordDispatch(pipeline, in args, groups);

        public void DispatchIndirect<TArgs>(
            IComputePipeline<TArgs> pipeline,
            in TArgs args,
            Slice<BufferId, uint> groups)
            where TArgs : struct, IBindings<BufferId, TextureId>
        {
            if (groups.Length != 3)
                throw new ArgumentException("Expected three workgroup counts.", nameof(groups));
            var bytes = groups.AsBytes();
            var indirect = device.Validate(bytes, BufferUsage.Indirect);
            RecordDispatch(pipeline, in args, default, indirect, bytes.First);
        }

        private void RecordDispatch<TArgs>(
            IComputePipeline<TArgs> pipeline,
            in TArgs args,
            Grid groups,
            BufferOwner? indirect = null,
            ulong byteOffset = 0)
            where TArgs : struct, IBindings<BufferId, TextureId>
        {
            if (pipeline is not ComputeEntry<TArgs> entry || !ReferenceEquals(entry.Device, device))
                throw new ArgumentException("Unknown compute pipeline.", nameof(pipeline));
            if (indirect == null) {
                var limits = device.Limits;
                if (groups.X > limits.MaxGroupsX || groups.Y > limits.MaxGroupsY || groups.Z > limits.MaxGroupsZ)
                    throw new ArgumentOutOfRangeException(nameof(groups));
                if (groups.X == 0 || groups.Y == 0 || groups.Z == 0) return;
            }
            var resources = Prepare(entry, in args, indirect: indirect?.Id ?? default);
            if (batch.IsFaulted) throw new InvalidOperationException("The batch already failed.");
            // The job can catch a binder exception after recording has started.
            batch.JobHasCommands = true;
            batch.IsFaulted = true;
            device.PreparePass(commands);
            try {
                if (entry.Native is { } native) batch.Keep(native.Bind(commands, resources, null));
                else entry.Bind!(commands, in args);
                try {
                    if (indirect == null) device.EncodeDispatch(commands, groups);
                    else device.EncodeDispatchIndirect(commands, indirect.Buffer, byteOffset);
                }
                finally {
                    entry.Native?.End(commands);
                    entry.End?.Invoke(commands, in args);
                }
            }
            finally {
                device.EndPass(commands);
            }
            batch.IsFaulted = false;
        }

        public void Draw<TArgs>(IRenderPipeline<TArgs> pipeline, in TArgs args, DrawRange draw)
            where TArgs : struct, IBindings<BufferId, TextureId>
        {
            if (pipeline is not RenderEntry<TArgs> entry || !ReferenceEquals(entry.Device, device)
                || color == null || color.Desc.Format != entry.Color)
                throw new ArgumentException("Unknown or incompatible render pipeline.", nameof(pipeline));
            var resources = Prepare(entry, in args, target);
            if (batch.IsFaulted) throw new InvalidOperationException("The batch already failed.");
            // The job can catch a binder exception after recording has started.
            batch.IsFaulted = true;
            var attachment = target with { Load = batch.JobHasCommands ? LoadOp.Load : target.Load, Store = StoreOp.Store };
            batch.JobHasCommands = true;
            device.PreparePass(commands);
            try {
                if (entry.Native is { } native) batch.Keep(native.Bind(commands, resources, attachment));
                else entry.Bind!(commands, in attachment, in args);
                try {
                    device.EncodeDraw(commands, draw);
                }
                finally {
                    entry.Native?.End(commands);
                    entry.End?.Invoke(commands, in attachment, in args);
                }
            }
            finally {
                device.EndPass(commands);
            }
            batch.IsFaulted = false;
        }
    }
}
