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
    private sealed unsafe partial class Submission
    {
        private readonly List<Resource> _owned = [];
        private readonly HeapPages _views = new(D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV, 1024);
        private readonly HeapPages _samplers = new(D3D12_DESCRIPTOR_HEAP_TYPE_SAMPLER, 64);
        private readonly HeapPages _targets = new(D3D12_DESCRIPTOR_HEAP_TYPE_RTV, 32);

        private Resource Own(Resource value)
        {
            _owned.Add(value);
            return value;
        }

        private readonly record struct Table(Heap Heap, D3D12_CPU_DESCRIPTOR_HANDLE Cpu, D3D12_GPU_DESCRIPTOR_HANDLE Gpu);

        private sealed class HeapPages(D3D12_DESCRIPTOR_HEAP_TYPE type, int capacity) : IDisposable
        {
            private readonly List<(Table Start, int Count)> _pages = [];
            private int _page;
            private int _offset;
            public uint Stride { get; private set; }

            public Table Allocate(ComPtr<ID3D12Device> device, int count)
            {
                if (count == 0) return default;
                // A root table must fit in one heap. Keep spilled heaps alive for earlier commands.
                while (_page < _pages.Count && count > _pages[_page].Count - _offset) {
                    _page++;
                    _offset = 0;
                }
                if (_page == _pages.Count) {
                    var size = Math.Max(capacity, count);
                    Stride = Dx12.GetDescriptorHandleIncrementSize(device, type);
                    var heap = Dx12.CreateDescriptorHeap(device, new() {
                        Type = type,
                        NumDescriptors = (uint)size,
                        Flags = type == D3D12_DESCRIPTOR_HEAP_TYPE_RTV
                            ? 0 : D3D12_DESCRIPTOR_HEAP_FLAGS.D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE
                    });
                    using var lease = heap.Borrow();
                    D3D12_CPU_DESCRIPTOR_HANDLE cpu;
                    D3D12_GPU_DESCRIPTOR_HANDLE gpu = default;
                    lease.Pointer->GetCPUDescriptorHandleForHeapStart(&cpu);
                    if (type != D3D12_DESCRIPTOR_HEAP_TYPE_RTV)
                        lease.Pointer->GetGPUDescriptorHandleForHeapStart(&gpu);
                    _pages.Add((new Table(heap, cpu, gpu), size));
                }
                var (handle, view, start) = _pages[_page].Start;
                view.ptr += (uint)_offset * Stride;
                start.ptr += (uint)_offset * Stride;
                _offset += count;
                return new(handle, view, start);
            }

            public void Reset() => _page = _offset = 0;

            public void Dispose()
            {
                foreach (var page in _pages) page.Start.Heap.Dispose();
            }
        }

        public void Bind(Commands commands, ReadOnlySpan<BoundResource> resources, bool render, int views, int samplers,
            Dictionary<(Resource, uint), D3D12_RESOURCE_STATES> states)
        {
            if (resources.IsEmpty) return;
            using var source = _device.Device.Borrow();
            using var list = commands.Borrow();
            var viewTable = _views.Allocate(_device.Device, views);
            var samplerTable = _samplers.Allocate(_device.Device, samplers);
            using var viewHeap = views == 0 ? default : viewTable.Heap.Borrow();
            using var samplerHeap = samplers == 0 ? default : samplerTable.Heap.Borrow();
            var heaps = stackalloc ID3D12DescriptorHeap*[2];
            uint count = 0;
            if (views > 0) heaps[count++] = viewHeap.Pointer;
            if (samplers > 0) heaps[count++] = samplerHeap.Pointer;
            list.Pointer->SetDescriptorHeaps(count, heaps);
            for (uint index = 0; index < count; index++) {
                var start = index == 0 && views > 0 ? viewTable.Gpu : samplerTable.Gpu;
                if (render) list.Pointer->SetGraphicsRootDescriptorTable(index + 1, start);
                else list.Pointer->SetComputeRootDescriptorTable(index, start);
            }

            var view = viewTable.Cpu;
            var sampler = samplerTable.Cpu;

            foreach (ref readonly var resource in resources) {
                switch (resource.Info.Kind) {
                    case BindingKind.StorageBuffer:
                        var buffer = _device.GetBuffer(resource.Buffer.Id);
                        var slice = resource.Buffer;
                        if (resource.ReadAliasesWrite) {
                            buffer = CopySlice(commands, buffer, slice);
                            slice = slice with { First = 0 };
                        }
                        states[(buffer, 0)] = resource.Info.Access == BindingAccess.Read
                            ? D3D12_RESOURCE_STATE_ALL_SHADER_RESOURCE : D3D12_RESOURCE_STATE_UNORDERED_ACCESS;
                        WriteStorage(source.Pointer, view, buffer, slice, resource.Info);
                        break;
                    case BindingKind.UniformBuffer:
                        WriteConstants(source.Pointer, view, resource.Constants.Span);
                        break;
                    case BindingKind.Texture2D:
                        var texture = _device.GetTexture(resource.Texture.Id);
                        var desc = _device.GetTextureDesc(resource.Texture.Id);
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
                        sampler.ptr += _samplers.Stride;
                        continue;
                }
                view.ptr += _views.Stride;
            }
        }

        private Resource CopySlice(Commands commands, Resource source, Slice<BufferId, byte> slice)
        {
            var copy = Own(Dx12.CreateBuffer(_device.Device, slice.Length));
            Dx12.Transition(commands, source, D3D12_RESOURCE_STATE_COMMON, D3D12_RESOURCE_STATE_COPY_SOURCE);
            Dx12.Transition(commands, copy, D3D12_RESOURCE_STATE_COMMON, D3D12_RESOURCE_STATE_COPY_DEST);
            Dx12.CopyBuffer(commands, source, copy, slice.Length, slice.First);
            Dx12.Transition(commands, copy, D3D12_RESOURCE_STATE_COPY_DEST, D3D12_RESOURCE_STATE_COMMON);
            Dx12.Transition(commands, source, D3D12_RESOURCE_STATE_COPY_SOURCE, D3D12_RESOURCE_STATE_COMMON);
            return copy;
        }

        private Resource CopyLayer(Commands commands, Resource source, TextureDesc desc, Subresources range)
        {
            var copy = Own(_device.CreateTextureCore(desc with { Layers = 1, Usage = TextureUsage.Sampled }));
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
            var (page, offset, size) = WritePage(constants, 256);
            var view = new D3D12_CONSTANT_BUFFER_VIEW_DESC {
                BufferLocation = page.Address + offset,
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
            var texture = _device.GetTexture(target.Color.Id);
            var desc = _device.GetTextureDesc(target.Color.Id);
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
            var view = _targets.Allocate(_device.Device, 1).Cpu;
            Dx12.CreateRenderTargetView(_device.Device, texture, view, rtv);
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

        private void ResetResources()
        {
            foreach (var owner in _owned) owner.Dispose();
            _owned.Clear();
            _views.Reset();
            _samplers.Reset();
            _targets.Reset();
            _page = 0;
            _offset = 0;
        }

        private void DisposeResources()
        {
            foreach (var owner in _owned) owner.Dispose();
            _views.Dispose();
            _samplers.Dispose();
            _targets.Dispose();
            foreach (var upload in _uploads) upload.Dispose();
        }
    }
}
