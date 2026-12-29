using Sia.Graphics;
using Sia.Shader.Layout;

namespace Sia.WebGPU;

public sealed partial class WgpuGraphicsDevice
{
    private const int k_StagingSize = 64 * 1024;
    private readonly StagingPages _copies = new(WGPUBufferUsage.CopySrc);
    private readonly StagingPages _uniforms = new(WGPUBufferUsage.Uniform);

    private int UniformAlignment => Math.Max(4, (int)_limits.MinUniformBufferOffsetAlignment);
    private static int Align(int value, int alignment) => (value + alignment - 1) & -alignment;

    private sealed class StagingPage
    {
        public WgpuHandle<WGPUBuffer> Buffer;
        public readonly byte[] Data = new byte[k_StagingSize];
        public int Size;
    }

    private sealed class StagingPages(WGPUBufferUsage usage) : IDisposable
    {
        private readonly List<StagingPage> _pages = [];
        private int _current;

        public StagingPage Reserve(WgpuHandle<WGPUDevice> device, int size, int alignment, out int start)
        {
            start = _current < _pages.Count ? Align(_pages[_current].Size, alignment) : 0;
            if (start + size > k_StagingSize) {
                _current++;
                start = 0;
            }
            if (_current == _pages.Count) {
                var page = new StagingPage();
                _pages.EnsureCapacity(_current + 1);
                var desc = WGPUBufferDescriptor.Default;
                desc.Size = k_StagingSize;
                desc.Usage = usage | WGPUBufferUsage.CopyDst;
                page.Buffer = Wgpu.CreateBuffer(device, desc);
                _pages.Add(page);
            }
            var result = _pages[_current];
            result.Size = start + size;
            return result;
        }

        public void Flush(WgpuHandle<WGPUQueue> queue)
        {
            for (var i = 0; i <= _current && i < _pages.Count; ++i) {
                var page = _pages[i];
                if (page.Size != 0) Wgpu.WriteBuffer<byte>(queue, page.Buffer, page.Data.AsSpan(0, page.Size));
            }
        }

        public void Reset()
        {
            for (var i = 0; i <= _current && i < _pages.Count; ++i) _pages[i].Size = 0;
            _current = 0;
        }

        public void Dispose()
        {
            foreach (var page in _pages) Wgpu.Release(ref page.Buffer);
        }
    }

    private readonly record struct GroupEntry(int Resource, uint Binding, int UniformOffset = 0);

    private struct Group
    {
        public WgpuHandle<WGPUBindGroupLayout> Layout;
        public GroupEntry[] Entries;
        public uint[] Offsets;
        public int UniformBytes;
        public WgpuHandle<WGPUBuffer> UniformBuffer;
        public BoundResource[] Previous;
        public WgpuHandle<WGPUBindGroup> Cached;
        public WgpuHandle<WGPUBindGroup> Transient;
    }

    private void PrepareGroup(WgpuHandle<WGPUCommandEncoder> encoder, ref Group group, ReadOnlySpan<BoundResource> resources)
    {
        // All dynamic uniforms in a group share one page. Only the offsets change between draws.
        var start = 0;
        var page = group.UniformBytes == 0 ? null
            : _uniforms.Reserve(_device, group.UniformBytes, UniformAlignment, out start);
        var buffer = page?.Buffer ?? default;
        var uniform = 0;
        var reuse = !group.Cached.IsNull && group.UniformBuffer == buffer;
        var transient = false;
        for (var i = 0; i < group.Entries.Length; i++) {
            ref readonly var entry = ref group.Entries[i];
            ref readonly var resource = ref resources[entry.Resource];
            ref readonly var previous = ref group.Previous[i];
            switch (resource.Info.Kind) {
                case BindingKind.StorageBuffer:
                    transient |= resource.ReadAliasesWrite;
                    reuse &= previous.Buffer == resource.Buffer;
                    break;
                case BindingKind.Texture2D:
                    transient |= resource.IsFrameTexture;
                    reuse &= previous.Texture == resource.Texture;
                    break;
                case BindingKind.Sampler:
                    reuse &= previous.Sampler == resource.Sampler;
                    break;
                case BindingKind.UniformBuffer when page != null:
                    var offset = start + entry.UniformOffset;
                    resource.Constants.Span.CopyTo(page.Data.AsSpan(offset));
                    group.Offsets[uniform++] = (uint)offset;
                    break;
                default:
                    // A non-dynamic uniform owns a fresh mapped buffer for this draw.
                    transient = true;
                    break;
            }
        }
        if (transient) {
            group.Transient = CreateGroup(encoder, group.Layout, group.Entries, resources, buffer);
            return;
        }
        if (reuse) return;

        var next = CreateGroup(encoder, group.Layout, group.Entries, resources, buffer);
        Wgpu.Release(ref group.Cached);
        group.Cached = next;
        group.UniformBuffer = buffer;
        for (var i = 0; i < group.Entries.Length; i++)
            group.Previous[i] = resources[group.Entries[i].Resource];
    }

    private unsafe WgpuHandle<WGPUBindGroup> CreateGroup(WgpuHandle<WGPUCommandEncoder> encoder,
        WgpuHandle<WGPUBindGroupLayout> layout, ReadOnlySpan<GroupEntry> map,
        ReadOnlySpan<BoundResource> resources, WgpuHandle<WGPUBuffer> uniforms)
    {
        var entries = map.Length <= 16
            ? stackalloc WGPUBindGroupEntry[map.Length]
            : new WGPUBindGroupEntry[map.Length];
        var count = 0;
        try {
            for (; count < map.Length; count++) {
                var (index, binding, _) = map[count];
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
                        entry.Buffer = uniforms.IsNull
                            ? CreateMappedBuffer(resource.Constants.Span, WGPUBufferUsage.Uniform).Pointer : uniforms.Pointer;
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
                    case BindingKind.UniformBuffer when uniforms.IsNull:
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
