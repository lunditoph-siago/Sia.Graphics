using System.Buffers;
using System.Runtime.CompilerServices;
using Sia.Shader.Layout;

namespace Sia.Graphics;

public abstract partial class GraphicsDevice<TBuffer, TCommands, TTexture>
{
    private void ValidateBindings<TArgs>(in TArgs args, IBindingValidation? expected, RenderTarget? target,
        Span<BoundResource> resources, Batch batch, BufferId indirect)
        where TArgs : struct, IBindings<BufferId, TextureId>
    {
        var layout = TArgs.Layout;
        var bindings = layout.GetBindings();
        BindingUse[]? rented = null;
        var uses = bindings.Length <= 32
            ? stackalloc BindingUse[bindings.Length]
            : (rented = ArrayPool<BindingUse>.Shared.Rent(bindings.Length)).AsSpan(0, bindings.Length);
        try {
            uses.Clear();
            var sink = new BindingValidator(this, bindings, uses, expected, target, resources, batch, indirect);
            args.Visit(ref sink);
            sink.Complete(layout);
        }
        finally {
            if (rented != null) ArrayPool<BindingUse>.Shared.Return(rented);
        }
    }

    private static bool SamplesAttachment(in Subresources view, in Subresources attachment)
        => view.FirstLayer == attachment.FirstLayer && attachment.FirstMip >= view.FirstMip
            && attachment.FirstMip - view.FirstMip < view.MipCount;

    // Indexed by the compact layout, independent of logical slot numbers and visit order.
    private readonly record struct BindingUse(bool Seen, int BufferSlot = 0, ulong Start = 0, ulong End = 0);

    private ref struct BindingValidator(GraphicsDevice<TBuffer, TCommands, TTexture> device,
        ReadOnlySpan<BindingInfo> bindings, Span<BindingUse> uses, IBindingValidation? expected, RenderTarget? target,
        Span<BoundResource> values, Batch batch, BufferId indirect)
        : IBindingSink<BufferId, TextureId>
    {
        private readonly ReadOnlySpan<BindingInfo> _bindings = bindings;
        private readonly Span<BindingUse> _uses = uses;
        private readonly Span<BoundResource> _values = values;
        private int _resources;
        private int _next;
        private ulong _seenBuffers;

        private int Find(int slot, BindingKind kind, Access access)
        {
            // Generated visitors normally follow layout order. Handwritten visitors may skip ahead.
            var start = _next < _bindings.Length && _bindings[_next].Slot.Index == slot ? _next : 0;
            for (var i = start; i < _bindings.Length; i++) {
                ref readonly var binding = ref _bindings[i];
                if (binding.Slot.Index != slot) continue;
                if (_uses[i].Seen || binding.Kind != kind || binding.Access != (BindingAccess)access)
                    throw new ArgumentException($"Duplicate or incompatible binding at slot {slot}.");
                _next = i + 1;
                return i;
            }
            throw new ArgumentException($"Undeclared binding at slot {slot}.");
        }

        public void Storage<T>(int slot, in Slice<BufferId, T> view, Access access)
            where T : unmanaged
        {
            var index = Find(slot, BindingKind.StorageBuffer, access);
            var layout = _bindings[index].Data!;
            var bytes = view.AsBytes();
            device.Validate(bytes, BufferUsage.Storage);
            if (bytes.Id == indirect)
                throw new ArgumentException("The indirect buffer cannot be bound as storage in the same dispatch.");
            if (Unsafe.SizeOf<T>() != layout.Stride || bytes.First % (uint)layout.Alignment != 0
                || bytes.First % device.Limits.StorageAlignment != 0)
                throw new ArgumentException($"Storage stride or alignment mismatch at slot {slot}.");
            if (!_values.IsEmpty) _values[index] = new(_bindings[index], bytes, default, default, default);
            var end = bytes.First + bytes.Length;
            // A clear bit proves uniqueness. Collisions still take the exact range check.
            var bit = 1UL << (bytes.Id.Slot & 63);
            if ((_seenBuffers & bit) != 0) CheckAliases(slot, index, bytes, end, access == Access.Read);
            // A custom visitor can retry a rejected slot. Only report an accepted slice to the graph.
            expected?.Storage(slot, in view, access);
            _seenBuffers |= bit;
            _uses[index] = new(true, bytes.Id.Slot, bytes.First, end);
            _resources++;
        }

        private void CheckAliases(int slot, int index, in Slice<BufferId, byte> bytes, ulong end, bool read)
        {
            for (var i = 0; i < _uses.Length; i++) {
                ref readonly var use = ref _uses[i];
                if (use.BufferSlot != bytes.Id.Slot) continue;
                var previousRead = _bindings[i].Access == BindingAccess.Read;
                if (read && previousRead) continue;
                if (bytes.First < use.End && use.Start < end)
                    throw new ArgumentException($"Overlapping writable storage at slot {slot}.");
                // Backends with whole-buffer usage rules must snapshot the disjoint read slice.
                if (read != previousRead && !_values.IsEmpty) {
                    ref var source = ref _values[read ? index : i];
                    source = source with { ReadAliasesWrite = true };
                }
            }
        }

        public void Texture(int slot, in TextureView<TextureId> view, Access access)
        {
            var index = Find(slot, BindingKind.Texture2D, access);
            var texture = device.Resolve(view.Id);
            batch.CheckSample(texture, view.Range);
            var desc = texture.Desc;
            var range = view.Range;
            if ((desc.Usage & TextureUsage.Sampled) == 0
                || range.Aspect != (desc.Format == Format.Depth32Float ? Aspect.Depth : Aspect.Color)
                || range.LayerCount != 1 || range.FirstLayer >= desc.Layers
                || range.MipCount == 0 || range.FirstMip >= desc.Mips || range.MipCount > desc.Mips - range.FirstMip)
                throw new ArgumentException($"Invalid sampled 2D texture at slot {slot}.");
            if (target is { } draw && view.Id == draw.Color.Id && SamplesAttachment(range, draw.Color.Range))
                throw new ArgumentException($"The sampled texture overlaps the color attachment at slot {slot}.");
            expected?.Texture(slot, in view, access);
            if (!_values.IsEmpty)
                _values[index] = new(_bindings[index], default, view, default, default) { IsFrameTexture = texture.Chain != null };
            _uses[index] = new(true);
            _resources++;
        }

        public void Sampler(int slot, in SamplerDesc desc)
        {
            var index = Find(slot, BindingKind.Sampler, Access.Read);
            if (!Enum.IsDefined(desc.Filter) || !Enum.IsDefined(desc.U) || !Enum.IsDefined(desc.V))
                throw new ArgumentException($"Invalid sampler at slot {slot}.");
            if (!_values.IsEmpty) _values[index] = new(_bindings[index], default, default, desc, default);
            _uses[index] = new(true);
        }

        public void Constants<T>(int slot, in T data, ConstantPacker<T> pack)
            where T : unmanaged
        {
            ArgumentNullException.ThrowIfNull(pack);
            var index = Find(slot, BindingKind.UniformBuffer, Access.Read);
            if (!_values.IsEmpty) {
                var bytes = _values[index].Constants;
                if (bytes.IsEmpty) bytes = new byte[_bindings[index].Data!.ByteSize];
                else bytes.Span.Clear();
                pack(in data, bytes.Span);
                _values[index] = new(_bindings[index], default, default, default, bytes);
            }
            _uses[index] = new(true);
        }

        public readonly void Complete(ShaderLayout layout)
        {
            for (var i = 0; i < _uses.Length; i++) {
                if (!_uses[i].Seen)
                    throw new ArgumentException($"Missing binding at slot {_bindings[i].Slot.Index}.");
            }
            expected?.Complete(layout, target, _resources);
        }
    }
}
