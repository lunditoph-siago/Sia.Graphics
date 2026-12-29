using static Sia.D3D12.Native.D3D12_RESOURCE_BARRIER_TYPE;

namespace Sia.D3D12;

public static unsafe partial class Dx12
{
    public static void CopyBuffer(
        ComPtr<ID3D12GraphicsCommandList> commands,
        ComPtr<ID3D12Resource> source,
        ComPtr<ID3D12Resource> destination,
        ulong byteCount,
        ulong sourceByteOffset = 0,
        ulong destinationByteOffset = 0)
    {
        using var list = commands.Borrow();
        using var dst = destination.Borrow();
        using var src = source.Borrow();
        list.Pointer->CopyBufferRegion(dst.Pointer, destinationByteOffset, src.Pointer, sourceByteOffset, byteCount);
    }

    public static void CopyResource(
        ComPtr<ID3D12GraphicsCommandList> commands,
        ComPtr<ID3D12Resource> destination,
        ComPtr<ID3D12Resource> source)
    {
        using var list = commands.Borrow();
        using var dst = destination.Borrow();
        using var src = source.Borrow();
        list.Pointer->CopyResource(dst.Pointer, src.Pointer);
    }

    public static void CopyTextureToBuffer(
        ComPtr<ID3D12GraphicsCommandList> commands,
        ComPtr<ID3D12Resource> destination,
        in D3D12_PLACED_SUBRESOURCE_FOOTPRINT layout,
        ComPtr<ID3D12Resource> source,
        uint subresource = 0)
    {
        using var buffer = destination.Borrow();
        using var texture = source.Borrow();
        var dst = new D3D12_TEXTURE_COPY_LOCATION {
            pResource = buffer.Pointer, Type = D3D12_TEXTURE_COPY_TYPE.D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT
        };
        dst.Data.PlacedFootprint = layout;
        var src = new D3D12_TEXTURE_COPY_LOCATION { pResource = texture.Pointer };
        src.Data.SubresourceIndex = subresource;
        CopyTextureRegion(commands, in dst, in src);
    }

    public static void CopyBufferToTexture(
        ComPtr<ID3D12GraphicsCommandList> commands,
        ComPtr<ID3D12Resource> destination,
        uint subresource,
        ComPtr<ID3D12Resource> source,
        in D3D12_PLACED_SUBRESOURCE_FOOTPRINT layout)
    {
        using var buffer = source.Borrow();
        using var texture = destination.Borrow();
        var dst = new D3D12_TEXTURE_COPY_LOCATION { pResource = texture.Pointer };
        dst.Data.SubresourceIndex = subresource;
        var src = new D3D12_TEXTURE_COPY_LOCATION {
            pResource = buffer.Pointer, Type = D3D12_TEXTURE_COPY_TYPE.D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT
        };
        src.Data.PlacedFootprint = layout;
        CopyTextureRegion(commands, in dst, in src);
    }

    public static void CopyTextureRegion(
        ComPtr<ID3D12GraphicsCommandList> commands,
        in D3D12_TEXTURE_COPY_LOCATION destination,
        in D3D12_TEXTURE_COPY_LOCATION source,
        uint x = 0, uint y = 0, uint z = 0,
        D3D12_BOX? sourceRegion = null)
    {
        using var list = commands.Borrow();
        var region = sourceRegion.GetValueOrDefault();
        fixed (D3D12_TEXTURE_COPY_LOCATION* dst = &destination, src = &source) {
            list.Pointer->CopyTextureRegion(dst, x, y, z, src, sourceRegion.HasValue ? &region : null);
        }
    }

    public static void ResourceBarrier(
        ComPtr<ID3D12GraphicsCommandList> commands,
        scoped ReadOnlySpan<D3D12_RESOURCE_BARRIER> barriers)
    {
        using var list = commands.Borrow();
        if (barriers.IsEmpty) return;
        fixed (D3D12_RESOURCE_BARRIER* data = barriers) {
            list.Pointer->ResourceBarrier((uint)barriers.Length, data);
        }
    }

    public static void Transition(
        ComPtr<ID3D12GraphicsCommandList> commands,
        ComPtr<ID3D12Resource> resource,
        D3D12_RESOURCE_STATES before,
        D3D12_RESOURCE_STATES after,
        uint subresource = uint.MaxValue)
    {
        using var list = commands.Borrow();
        using var target = resource.Borrow();
        var barrier = TransitionBarrier(target.Pointer, before, after, subresource);
        list.Pointer->ResourceBarrier(1, &barrier);
    }

    internal static D3D12_RESOURCE_BARRIER TransitionBarrier(ID3D12Resource* resource,
        D3D12_RESOURCE_STATES before, D3D12_RESOURCE_STATES after, uint subresource = uint.MaxValue)
    {
        var barrier = new D3D12_RESOURCE_BARRIER { Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION };
        barrier.Data.Transition = new() {
            pResource = resource,
            Subresource = subresource,
            StateBefore = before,
            StateAfter = after
        };
        return barrier;
    }

    internal static void RestoreTransitions(ComPtr<ID3D12GraphicsCommandList> commands,
        scoped Span<D3D12_RESOURCE_BARRIER> barriers)
    {
        foreach (ref var barrier in barriers) {
            ref var transition = ref barrier.Data.Transition;
            (transition.StateBefore, transition.StateAfter) = (transition.StateAfter, transition.StateBefore);
        }
        ResourceBarrier(commands, barriers);
    }

    public static void UavBarrier(ComPtr<ID3D12GraphicsCommandList> commands, ComPtr<ID3D12Resource> resource)
    {
        using var list = commands.Borrow();
        using var target = resource.Borrow();
        var barrier = new D3D12_RESOURCE_BARRIER { Type = D3D12_RESOURCE_BARRIER_TYPE_UAV };
        barrier.Data.UAV.pResource = target.Pointer;
        list.Pointer->ResourceBarrier(1, &barrier);
    }
}
