using System.Runtime.InteropServices;
using static Sia.D3D12.Native.D3D12_HEAP_TYPE;
using static Sia.D3D12.Native.D3D12_RESOURCE_DIMENSION;
using static Sia.D3D12.Native.D3D12_RESOURCE_STATES;

namespace Sia.D3D12;

public static unsafe partial class Dx12
{
    public static ComPtr<ID3D12Resource> CreateBuffer(
        ComPtr<ID3D12Device> device,
        ulong size,
        D3D12_HEAP_TYPE heapType = D3D12_HEAP_TYPE_DEFAULT,
        D3D12_RESOURCE_FLAGS flags = 0,
        D3D12_RESOURCE_STATES initialState = D3D12_RESOURCE_STATE_COMMON)
    {
        ArgumentOutOfRangeException.ThrowIfZero(size);
        if (initialState == D3D12_RESOURCE_STATE_COMMON) {
            initialState = heapType switch {
                D3D12_HEAP_TYPE_UPLOAD or D3D12_HEAP_TYPE_GPU_UPLOAD => D3D12_RESOURCE_STATE_GENERIC_READ,
                D3D12_HEAP_TYPE_READBACK => D3D12_RESOURCE_STATE_COPY_DEST,
                _ => initialState
            };
        }
        var heap = new D3D12_HEAP_PROPERTIES { Type = heapType, CreationNodeMask = 1, VisibleNodeMask = 1 };
        var desc = new D3D12_RESOURCE_DESC {
            Dimension = D3D12_RESOURCE_DIMENSION_BUFFER,
            Width = size,
            Height = 1,
            DepthOrArraySize = 1,
            MipLevels = 1,
            SampleDesc = new() { Count = 1 },
            Layout = D3D12_TEXTURE_LAYOUT.D3D12_TEXTURE_LAYOUT_ROW_MAJOR,
            Flags = flags
        };
        return CreateCommittedResource(device, in heap, in desc, initialState);
    }

    public static ComPtr<ID3D12Resource> CreateCommittedResource(
        ComPtr<ID3D12Device> device,
        in D3D12_HEAP_PROPERTIES heap,
        in D3D12_RESOURCE_DESC descriptor,
        D3D12_RESOURCE_STATES initialState,
        D3D12_HEAP_FLAGS flags = 0,
        D3D12_CLEAR_VALUE? clearValue = null)
    {
        using var source = device.Borrow();
        var iid = ID3D12Resource.Iid;
        var clear = clearValue.GetValueOrDefault();
        void* resource;
        fixed (D3D12_HEAP_PROPERTIES* properties = &heap)
        fixed (D3D12_RESOURCE_DESC* desc = &descriptor) {
            Check(source.Pointer->CreateCommittedResource(properties, flags, desc, initialState,
                clearValue.HasValue ? &clear : null, &iid, &resource));
        }
        return ComPtr<ID3D12Resource>.Attach((ID3D12Resource*)resource);
    }

    public static ulong GetGpuVirtualAddress(ComPtr<ID3D12Resource> resource)
    {
        using var buffer = resource.Borrow();
        return buffer.Pointer->GetGPUVirtualAddress();
    }

    public static D3D12_RESOURCE_DESC GetResourceDesc(ComPtr<ID3D12Resource> resource)
    {
        using var source = resource.Borrow();
        D3D12_RESOURCE_DESC desc;
        source.Pointer->GetDesc(&desc);
        return desc;
    }

    public static void WriteBuffer<T>(
        ComPtr<ID3D12Resource> destination,
        scoped ReadOnlySpan<T> data,
        ulong byteOffset = 0) where T : unmanaged
    {
        using var buffer = destination.Borrow();
        var bytes = MemoryMarshal.AsBytes(data);
        var written = GetBufferRange(buffer.Pointer, byteOffset, bytes.Length);
        if (bytes.IsEmpty) return;
        var empty = default(D3D12_RANGE);
        void* mapped;
        Check(buffer.Pointer->Map(0, &empty, &mapped));
        try {
            bytes.CopyTo(new Span<byte>((byte*)mapped + written.Begin, bytes.Length));
        }
        finally {
            buffer.Pointer->Unmap(0, &written);
        }
    }

    /// <summary>Wait for GPU writes to complete before reading a readback buffer.</summary>
    public static void ReadBuffer<T>(
        ComPtr<ID3D12Resource> source,
        scoped Span<T> data,
        ulong byteOffset = 0) where T : unmanaged
    {
        using var buffer = source.Borrow();
        var bytes = MemoryMarshal.AsBytes(data);
        var range = GetBufferRange(buffer.Pointer, byteOffset, bytes.Length);
        if (bytes.IsEmpty) return;
        void* mapped;
        Check(buffer.Pointer->Map(0, &range, &mapped));
        try {
            new ReadOnlySpan<byte>((byte*)mapped + range.Begin, bytes.Length).CopyTo(bytes);
        }
        finally {
            var empty = default(D3D12_RANGE);
            buffer.Pointer->Unmap(0, &empty);
        }
    }

    private static D3D12_RANGE GetBufferRange(ID3D12Resource* buffer, ulong byteOffset, int size)
    {
        D3D12_RESOURCE_DESC desc;
        buffer->GetDesc(&desc);
        if (desc.Dimension != D3D12_RESOURCE_DIMENSION_BUFFER)
            throw new ArgumentException("Expected a buffer resource.", nameof(buffer));
        if (byteOffset > desc.Width || (ulong)size > desc.Width - byteOffset)
            throw new ArgumentOutOfRangeException(nameof(byteOffset), "The mapped range exceeds the buffer size.");
        return new D3D12_RANGE { Begin = (nuint)byteOffset, End = checked((nuint)(byteOffset + (ulong)size)) };
    }
}
