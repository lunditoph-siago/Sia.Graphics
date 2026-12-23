using Sia.Graphics;
using Sia.Shader.Layout;
using static Sia.D3D12.Native.D3D12_DESCRIPTOR_HEAP_TYPE;
using static Sia.D3D12.Native.D3D12_RESOURCE_STATES;
using static Sia.D3D12.Native.D3D12_TEXTURE_ADDRESS_MODE;
using Commands = Sia.D3D12.ComPtr<Sia.D3D12.Native.ID3D12GraphicsCommandList>;
using Heap = Sia.D3D12.ComPtr<Sia.D3D12.Native.ID3D12DescriptorHeap>;
using Resource = Sia.D3D12.ComPtr<Sia.D3D12.Native.ID3D12Resource>;

namespace Sia.D3D12;

public sealed partial class Dx12GraphicsDevice
{
    // Nothing in these heaps may be overwritten while an earlier draw or dispatch is in flight.
    private sealed unsafe class Descriptors(Dx12GraphicsDevice device) : IDisposable
    {
        private readonly List<IDisposable> _owned = [];

        private T Own<T>(T value) where T : IDisposable
        {
            _owned.Add(value);
            return value;
        }

        private Heap CreateHeap(D3D12_DESCRIPTOR_HEAP_TYPE type, int count) =>
            Own(Dx12.CreateDescriptorHeap(device.Device, new() {
                Type = type,
                NumDescriptors = (uint)count,
                Flags = type == D3D12_DESCRIPTOR_HEAP_TYPE_RTV
                    ? 0 : D3D12_DESCRIPTOR_HEAP_FLAGS.D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE
            }));

        public void Bind(Commands commands, ReadOnlySpan<BoundResource> resources, bool render, int views, int samplers,
            Dictionary<(Resource, uint), D3D12_RESOURCE_STATES> states)
        {
            if (resources.IsEmpty) return;
            using var source = device.Device.Borrow();
            using var list = commands.Borrow();
            using var viewHeap = views == 0 ? default : CreateHeap(D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV, views).Borrow();
            using var samplerHeap = samplers == 0 ? default : CreateHeap(D3D12_DESCRIPTOR_HEAP_TYPE_SAMPLER, samplers).Borrow();
            var heaps = stackalloc ID3D12DescriptorHeap*[2];
            uint count = 0;
            if (views > 0) heaps[count++] = viewHeap.Pointer;
            if (samplers > 0) heaps[count++] = samplerHeap.Pointer;
            list.Pointer->SetDescriptorHeaps(count, heaps);
            for (uint index = 0; index < count; index++) {
                D3D12_GPU_DESCRIPTOR_HANDLE start;
                heaps[index]->GetGPUDescriptorHandleForHeapStart(&start);
                if (render) list.Pointer->SetGraphicsRootDescriptorTable(index, start);
                else list.Pointer->SetComputeRootDescriptorTable(index, start);
            }

            var view = default(D3D12_CPU_DESCRIPTOR_HANDLE);
            var sampler = default(D3D12_CPU_DESCRIPTOR_HANDLE);
            if (views > 0) viewHeap.Pointer->GetCPUDescriptorHandleForHeapStart(&view);
            if (samplers > 0) samplerHeap.Pointer->GetCPUDescriptorHandleForHeapStart(&sampler);
            var viewSize = source.Pointer->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
            var samplerSize = source.Pointer->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_SAMPLER);

            foreach (ref readonly var resource in resources) {
                if (resource.Info.Kind == BindingKind.StorageBuffer && resource.Info.Access != BindingAccess.Read)
                    states[(device.GetBuffer(resource.Buffer.Id), 0)] = D3D12_RESOURCE_STATE_UNORDERED_ACCESS;
            }
            foreach (ref readonly var resource in resources) {
                switch (resource.Info.Kind) {
                    case BindingKind.StorageBuffer:
                        var buffer = device.GetBuffer(resource.Buffer.Id);
                        var slice = resource.Buffer;
                        if (resource.Info.Access == BindingAccess.Read) {
                            // D3D12 tracks the whole buffer. A disjoint read slice cannot be
                            // in SRV state while another slice is bound as a UAV.
                            if (states.TryGetValue((buffer, 0), out var state) && state == D3D12_RESOURCE_STATE_UNORDERED_ACCESS) {
                                buffer = CopySlice(commands, buffer, slice);
                                slice = slice with { First = 0 };
                            }
                            states[(buffer, 0)] = D3D12_RESOURCE_STATE_ALL_SHADER_RESOURCE;
                        }
                        WriteStorage(source.Pointer, view, buffer, slice, resource.Info);
                        break;
                    case BindingKind.UniformBuffer:
                        WriteConstants(source.Pointer, view, resource.Constants.Span);
                        break;
                    case BindingKind.Texture2D:
                        var texture = device.GetTexture(resource.Texture.Id);
                        var desc = device.GetTextureDesc(resource.Texture.Id);
                        var range = resource.Texture.Range;
                        // A Texture2D SRV cannot address one slice of a texture array.
                        if (desc.Layers > 1)
                            texture = CopyLayer(commands, texture, desc, range);
                        for (var mip = range.FirstMip; mip < range.FirstMip + range.MipCount; ++mip)
                            states[(texture, mip)] = D3D12_RESOURCE_STATE_ALL_SHADER_RESOURCE;
                        WriteTexture(source.Pointer, view, texture, desc.Format, range);
                        break;
                    case BindingKind.Sampler:
                        WriteSampler(source.Pointer, sampler, resource.Sampler);
                        sampler.ptr += samplerSize;
                        continue;
                }
                view.ptr += viewSize;
            }
        }

        private Resource CopySlice(Commands commands, Resource source, Slice<BufferId, byte> slice)
        {
            var copy = Own(Dx12.CreateBuffer(device.Device, slice.Length));
            Dx12.Transition(commands, source, D3D12_RESOURCE_STATE_COMMON, D3D12_RESOURCE_STATE_COPY_SOURCE);
            Dx12.Transition(commands, copy, D3D12_RESOURCE_STATE_COMMON, D3D12_RESOURCE_STATE_COPY_DEST);
            Dx12.CopyBuffer(commands, source, copy, slice.Length, slice.First);
            Dx12.Transition(commands, copy, D3D12_RESOURCE_STATE_COPY_DEST, D3D12_RESOURCE_STATE_COMMON);
            Dx12.Transition(commands, source, D3D12_RESOURCE_STATE_COPY_SOURCE, D3D12_RESOURCE_STATE_COMMON);
            return copy;
        }

        private Resource CopyLayer(Commands commands, Resource source, TextureDesc desc, Subresources range)
        {
            var copy = Own(device.CreateTextureCore(desc with { Layers = 1, Usage = TextureUsage.Sampled }));
            using var from = source.Borrow();
            using var to = copy.Borrow();
            var src = new D3D12_TEXTURE_COPY_LOCATION { pResource = from.Pointer };
            var dst = new D3D12_TEXTURE_COPY_LOCATION { pResource = to.Pointer };
            for (var mip = range.FirstMip; mip < range.FirstMip + range.MipCount; ++mip) {
                var index = range.FirstLayer * desc.Mips + mip;
                src.Data.SubresourceIndex = index;
                dst.Data.SubresourceIndex = mip;
                Dx12.Transition(commands, source, D3D12_RESOURCE_STATE_COMMON, D3D12_RESOURCE_STATE_COPY_SOURCE, index);
                Dx12.Transition(commands, copy, D3D12_RESOURCE_STATE_COMMON, D3D12_RESOURCE_STATE_COPY_DEST, mip);
                Dx12.CopyTextureRegion(commands, in dst, in src);
                Dx12.Transition(commands, copy, D3D12_RESOURCE_STATE_COPY_DEST, D3D12_RESOURCE_STATE_COMMON, mip);
                Dx12.Transition(commands, source, D3D12_RESOURCE_STATE_COPY_SOURCE, D3D12_RESOURCE_STATE_COMMON, index);
            }
            return copy;
        }

        private static void WriteStorage(ID3D12Device* device, D3D12_CPU_DESCRIPTOR_HANDLE handle,
            Resource buffer, Slice<BufferId, byte> slice, BindingInfo info)
        {
            using var native = buffer.Borrow();
            var stride = (uint)info.Data!.Stride;
            var first = slice.First / stride;
            var length = checked((uint)(slice.Length / stride));
            if (info.Access == BindingAccess.Read) {
                var srv = new D3D12_SHADER_RESOURCE_VIEW_DESC {
                    ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_BUFFER,
                    Shader4ComponentMapping = k_DefaultMapping
                };
                srv.Data.Buffer = new() { FirstElement = first, NumElements = length, StructureByteStride = stride };
                device->CreateShaderResourceView(native.Pointer, &srv, handle);
            }
            else {
                var uav = new D3D12_UNORDERED_ACCESS_VIEW_DESC {
                    ViewDimension = D3D12_UAV_DIMENSION.D3D12_UAV_DIMENSION_BUFFER
                };
                uav.Data.Buffer = new() { FirstElement = first, NumElements = length, StructureByteStride = stride };
                device->CreateUnorderedAccessView(native.Pointer, null, &uav, handle);
            }
        }

        private void WriteConstants(ID3D12Device* source, D3D12_CPU_DESCRIPTOR_HANDLE handle, ReadOnlySpan<byte> constants)
        {
            var size = ((uint)constants.Length + 255) & ~255u;
            var buffer = Own(Dx12.CreateBuffer(device.Device, size, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_UPLOAD));
            Dx12.WriteBuffer(buffer, constants);
            var view = new D3D12_CONSTANT_BUFFER_VIEW_DESC {
                BufferLocation = Dx12.GetGpuVirtualAddress(buffer),
                SizeInBytes = size
            };
            source->CreateConstantBufferView(&view, handle);
        }

        // D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING encodes RGBA with a mandatory nonzero bit.
        private const uint k_DefaultMapping = (1 << 12) | (3 << 9) | (2 << 6) | (1 << 3);

        private static void WriteTexture(ID3D12Device* source, D3D12_CPU_DESCRIPTOR_HANDLE handle,
            Resource texture, Format format, Subresources range)
        {
            var srv = new D3D12_SHADER_RESOURCE_VIEW_DESC {
                Format = ViewFormat(format),
                ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE2D,
                Shader4ComponentMapping = k_DefaultMapping
            };
            srv.Data.Texture2D = new() { MostDetailedMip = range.FirstMip, MipLevels = range.MipCount };
            using var native = texture.Borrow();
            source->CreateShaderResourceView(native.Pointer, &srv, handle);
        }

        private static void WriteSampler(ID3D12Device* source, D3D12_CPU_DESCRIPTOR_HANDLE handle, SamplerDesc sampler)
        {
            var desc = new D3D12_SAMPLER_DESC {
                Filter = sampler.Filter == Filter.Nearest
                    ? D3D12_FILTER.D3D12_FILTER_MIN_MAG_MIP_POINT : D3D12_FILTER.D3D12_FILTER_MIN_MAG_MIP_LINEAR,
                AddressU = sampler.U == AddressMode.Clamp ? D3D12_TEXTURE_ADDRESS_MODE_CLAMP : D3D12_TEXTURE_ADDRESS_MODE_WRAP,
                AddressV = sampler.V == AddressMode.Clamp ? D3D12_TEXTURE_ADDRESS_MODE_CLAMP : D3D12_TEXTURE_ADDRESS_MODE_WRAP,
                AddressW = D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
                MaxAnisotropy = 1,
                ComparisonFunc = D3D12_COMPARISON_FUNC.D3D12_COMPARISON_FUNC_ALWAYS,
                MaxLOD = float.MaxValue
            };
            source->CreateSampler(&desc, handle);
        }

        public void BeginRender(Commands commands, in RenderTarget target)
        {
            var texture = device.GetTexture(target.Color.Id);
            var desc = device.GetTextureDesc(target.Color.Id);
            var range = target.Color.Range;
            var rtv = new D3D12_RENDER_TARGET_VIEW_DESC { Format = ViewFormat(desc.Format) };
            if (desc.Layers > 1) {
                rtv.ViewDimension = D3D12_RTV_DIMENSION.D3D12_RTV_DIMENSION_TEXTURE2DARRAY;
                rtv.Data.Texture2DArray = new() {
                    FirstArraySlice = range.FirstLayer, ArraySize = 1, MipSlice = range.FirstMip
                };
            }
            else {
                rtv.ViewDimension = D3D12_RTV_DIMENSION.D3D12_RTV_DIMENSION_TEXTURE2D;
                rtv.Data.Texture2D.MipSlice = range.FirstMip;
            }
            var view = Dx12.GetCpuDescriptorHandleForHeapStart(CreateHeap(D3D12_DESCRIPTOR_HEAP_TYPE_RTV, 1));
            Dx12.CreateRenderTargetView(device.Device, texture, view, rtv);
            Dx12.SetRenderTargets(commands, [view]);
            var width = Math.Max(1, (int)desc.Width >> (int)range.FirstMip);
            var height = Math.Max(1, (int)desc.Height >> (int)range.FirstMip);
            Dx12.SetViewports(commands, [new() { Width = width, Height = height, MaxDepth = 1 }]);
            Dx12.SetScissorRects(commands, [new() { right = width, bottom = height }]);
            Dx12.SetPrimitiveTopology(commands, D3D_PRIMITIVE_TOPOLOGY.D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
            if (target.Load == LoadOp.Clear) {
                var color = target.ClearColor;
                Dx12.ClearRenderTargetView(commands, view, color.X, color.Y, color.Z, color.W);
            }
        }

        public void Dispose()
        {
            foreach (var owner in _owned) owner.Dispose();
            _owned.Clear();
        }
    }
}
