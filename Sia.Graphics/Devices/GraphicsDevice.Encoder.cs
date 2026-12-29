using Sia.Shader.Layout;

namespace Sia.Graphics;

public abstract partial class GraphicsDevice<TBuffer, TCommands, TTexture>
{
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
            device.ValidateBindings(entry.Layout, in args, expected, attachment, values, batch, indirect);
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
            if (batch.IsFaulted) throw new InvalidOperationException("The batch already failed.");
            // A job may catch a binder exception. Never submit the partially recorded commands.
            batch.JobHasCommands = true;
            batch.IsFaulted = true;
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
            batch.IsFaulted = false;
        }

        public void Draw<TArgs>(RenderPipeline<TArgs> pipeline, in TArgs args, DrawRange draw)
            where TArgs : struct, IBindings<BufferId, TextureId>
        {
            if (!device._pipelines.TryGetValue(pipeline.Id.Slot, out var owner)
                || owner is not PipelineOwner<RenderPipeline<TArgs>> entry
                || entry.Pipeline != pipeline || color == null || color.Desc.Format != pipeline.Color)
                throw new ArgumentException("Unknown or incompatible render pipeline.", nameof(pipeline));
            var resources = Prepare(entry, in args, target);
            if (batch.IsFaulted) throw new InvalidOperationException("The batch already failed.");
            // A job may catch a binder exception. Never submit the partially recorded commands.
            batch.IsFaulted = true;
            var attachment = target with { Load = batch.JobHasCommands ? LoadOp.Load : target.Load, Store = StoreOp.Store };
            batch.JobHasCommands = true;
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
            batch.IsFaulted = false;
        }
    }
}
