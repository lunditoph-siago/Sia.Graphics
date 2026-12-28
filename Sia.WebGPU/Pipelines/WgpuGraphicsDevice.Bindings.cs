using Sia.Graphics;
using Sia.Shader.Layout;

namespace Sia.WebGPU;

public sealed partial class WgpuGraphicsDevice
{
    private const int k_StagingSize = 64 * 1024;
    // Cached bind groups always refer to page zero. Only copies can advance to another page.
    private readonly List<StagingPage> _staging = [new()];
    private int _copyPage;

    private sealed class StagingPage
    {
        public WgpuHandle<WGPUBuffer> Buffer;
        public byte[]? Data;
        public int Size;
    }

    private struct Group
    {
        public WgpuHandle<WGPUBindGroupLayout> Layout;
        public (int Resource, uint Binding)[] Entries;
        public uint[] Offsets;
        public Slice<BufferId, byte>[] Buffers;
        public WgpuHandle<WGPUBindGroup> Cached;
        public WgpuHandle<WGPUBindGroup> Transient;
    }

    private void PrepareGroup(WgpuHandle<WGPUCommandEncoder> encoder, ref Group group, ReadOnlySpan<BoundResource> resources)
    {
        var page = _staging[0];
        var start = page.Size;
        var uniform = 0;
        var reuse = !group.Cached.IsNull;
        for (var i = 0; i < group.Entries.Length; i++) {
            ref readonly var resource = ref resources[group.Entries[i].Resource];
            if (resource.Info.Kind == BindingKind.StorageBuffer && !resource.ReadAliasesWrite) {
                if (group.Buffers[i] != resource.Buffer) reuse = false;
                continue;
            }
            if (resource.Info.Kind == BindingKind.UniformBuffer && group.Offsets.Length != 0
                && TryStage(page, resource.Constants.Span, Math.Max(4, (int)_limits.MinUniformBufferOffsetAlignment),
                    out group.Offsets[uniform++])) continue;

            // Copies, texture views and overflow buffers must stay local to this binding.
            page.Size = start;
            group.Offsets.AsSpan().Clear();
            group.Transient = CreateGroup(encoder, group.Layout, group.Entries, resources, false);
            return;
        }
        if (reuse) return;

        var next = CreateGroup(encoder, group.Layout, group.Entries, resources, true);
        Wgpu.Release(ref group.Cached);
        group.Cached = next;
        for (var i = 0; i < group.Entries.Length; i++)
            group.Buffers[i] = resources[group.Entries[i].Resource].Buffer;
    }

    private bool TryStage(StagingPage page, ReadOnlySpan<byte> data, int alignment, out uint offset)
    {
        var start = (page.Size + alignment - 1) & -alignment;
        offset = (uint)start;
        if (data.Length > k_StagingSize - start) return false;
        if (page.Buffer.IsNull) {
            var desc = WGPUBufferDescriptor.Default;
            desc.Size = k_StagingSize;
            desc.Usage = WGPUBufferUsage.Uniform | WGPUBufferUsage.CopyDst | WGPUBufferUsage.CopySrc;
            page.Data = new byte[k_StagingSize];
            page.Buffer = Wgpu.CreateBuffer(_device, desc);
        }
        // The next dispatch can immediately overwrite the caller's packing scratch.
        data.CopyTo(page.Data.AsSpan(start));
        page.Size = start + data.Length;
        return true;
    }

    private unsafe WgpuHandle<WGPUBindGroup> CreateGroup(WgpuHandle<WGPUCommandEncoder> encoder,
        WgpuHandle<WGPUBindGroupLayout> layout, ReadOnlySpan<(int Resource, uint Binding)> map,
        ReadOnlySpan<BoundResource> resources, bool staged)
    {
        var entries = map.Length <= 16
            ? stackalloc WGPUBindGroupEntry[map.Length]
            : new WGPUBindGroupEntry[map.Length];
        var count = 0;
        try {
            for (; count < map.Length; count++) {
                var (index, binding) = map[count];
                ref readonly var resource = ref resources[index];
                ref var entry = ref entries[count];
                entry = WGPUBindGroupEntry.Default;
                entry.Binding = binding;
                switch (resource.Info.Kind) {
                    case BindingKind.StorageBuffer:
                        if (resource.Buffer.Length > _limits.MaxStorageBufferBindingSize)
                            throw new ArgumentOutOfRangeException(nameof(resources), "Storage binding exceeds the WebGPU limit.");
                        var buffer = GetBuffer(resource.Buffer.Id);
                        if (resource.ReadAliasesWrite)
                            buffer = CopySlice(encoder, buffer, resource.Buffer);
                        else
                            entry.Offset = resource.Buffer.First;
                        entry.Size = resource.Buffer.Length;
                        entry.Buffer = buffer.Pointer;
                        break;
                    case BindingKind.UniformBuffer:
                        entry.Size = (ulong)resource.Constants.Length;
                        entry.Buffer = staged ? _staging[0].Buffer.Pointer : CreateMappedBuffer(resource.Constants.Span, WGPUBufferUsage.Uniform).Pointer;
                        break;
                    case BindingKind.Texture2D:
                        entry.TextureView = CreateView(resource.Texture).Pointer;
                        break;
                    case BindingKind.Sampler:
                        entry.Sampler = CreateSampler(resource.Sampler).Pointer;
                        break;
                }
            }
            fixed (WGPUBindGroupEntry* data = entries) {
                var desc = WGPUBindGroupDescriptor.Default;
                desc.Layout = layout.Pointer;
                desc.EntryCount = (nuint)entries.Length;
                desc.Entries = data;
                return Wgpu.CreateBindGroup(_device, desc);
            }
        }
        finally {
            for (var i = 0; i < count; i++) {
                ref readonly var entry = ref entries[i];
                ref readonly var resource = ref resources[map[i].Resource];
                switch (resource.Info.Kind) {
                    case BindingKind.StorageBuffer when resource.ReadAliasesWrite:
                    case BindingKind.UniformBuffer when !staged:
                        WgpuUnsafe.wgpuBufferRelease(entry.Buffer);
                        break;
                    case BindingKind.Texture2D:
                        WgpuUnsafe.wgpuTextureViewRelease(entry.TextureView);
                        break;
                    case BindingKind.Sampler:
                        WgpuUnsafe.wgpuSamplerRelease(entry.Sampler);
                        break;
                }
            }
        }
    }

    private WgpuHandle<WGPUBuffer> CopySlice(WgpuHandle<WGPUCommandEncoder> encoder,
        WgpuHandle<WGPUBuffer> source, Slice<BufferId, byte> slice)
    {
        var desc = WGPUBufferDescriptor.Default;
        desc.Size = slice.Length;
        desc.Usage = WGPUBufferUsage.Storage | WGPUBufferUsage.CopyDst;
        var copy = Wgpu.CreateBuffer(_device, desc);
        try {
            Wgpu.CopyBuffer(encoder, source, copy, slice.Length, slice.First);
            return copy;
        }
        catch {
            Wgpu.Release(ref copy);
            throw;
        }
    }

    private WgpuHandle<WGPUBuffer> CreateMappedBuffer(ReadOnlySpan<byte> data, WGPUBufferUsage usage)
    {
        var desc = WGPUBufferDescriptor.Default;
        desc.Size = (ulong)data.Length;
        desc.Usage = usage;
        desc.MappedAtCreation = 1;
        var buffer = Wgpu.CreateBuffer(_device, desc);
        try {
            Wgpu.WriteMappedRange(buffer, 0, data);
            Wgpu.UnmapBuffer(buffer);
            return buffer;
        }
        catch {
            Wgpu.Release(ref buffer);
            throw;
        }
    }

    private WgpuHandle<WGPUTextureView> CreateView(TextureView<TextureId> view)
    {
        if (view.Range.Aspect != Aspect.Color)
            throw new NotSupportedException("WebGPU Texture2D requires a sampled color view.");
        var desc = WGPUTextureViewDescriptor.Default;
        desc.Dimension = WGPUTextureViewDimension._2D;
        desc.BaseMipLevel = view.Range.FirstMip;
        desc.MipLevelCount = view.Range.MipCount;
        desc.BaseArrayLayer = view.Range.FirstLayer;
        desc.ArrayLayerCount = 1;
        return Wgpu.CreateTextureView(GetTexture(view.Id), desc);
    }

    private WgpuHandle<WGPUSampler> CreateSampler(SamplerDesc sampler)
    {
        var desc = WGPUSamplerDescriptor.Default;
        desc.AddressModeU = sampler.U == AddressMode.Clamp ? WGPUAddressMode.ClampToEdge : WGPUAddressMode.Repeat;
        desc.AddressModeV = sampler.V == AddressMode.Clamp ? WGPUAddressMode.ClampToEdge : WGPUAddressMode.Repeat;
        var linear = sampler.Filter == Filter.Linear;
        desc.MagFilter = desc.MinFilter = linear ? WGPUFilterMode.Linear : WGPUFilterMode.Nearest;
        desc.MipmapFilter = linear ? WGPUMipmapFilterMode.Linear : WGPUMipmapFilterMode.Nearest;
        return Wgpu.CreateSampler(_device, desc);
    }
}
