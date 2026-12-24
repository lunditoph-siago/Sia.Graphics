using Sia.Graphics;
using Sia.Shader.Layout;

namespace Sia.WebGPU;

public sealed partial class WgpuGraphicsDevice
{
    private unsafe WgpuHandle<WGPUBindGroup> CreateGroup(WgpuHandle<WGPUCommandEncoder> encoder,
        WgpuHandle<WGPUBindGroupLayout> layout, ReadOnlySpan<(int Resource, uint Binding)> map,
        ReadOnlySpan<BoundResource> resources)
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
                        entry.Buffer = CreateConstants(resource.Constants.Span).Pointer;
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
                    case BindingKind.UniformBuffer:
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

    private WgpuHandle<WGPUBuffer> CreateConstants(ReadOnlySpan<byte> data)
    {
        var desc = WGPUBufferDescriptor.Default;
        desc.Size = (ulong)data.Length;
        desc.Usage = WGPUBufferUsage.Uniform;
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
