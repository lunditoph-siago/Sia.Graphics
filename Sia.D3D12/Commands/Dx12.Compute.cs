using Sia.Graphics;

namespace Sia.D3D12;

public static unsafe partial class Dx12
{
    public static ComPtr<ID3D12CommandSignature> CreateDispatchSignature(ComPtr<ID3D12Device> device)
    {
        using var source = device.Borrow();
        var dispatch = new D3D12_INDIRECT_ARGUMENT_DESC {
            Type = D3D12_INDIRECT_ARGUMENT_TYPE.D3D12_INDIRECT_ARGUMENT_TYPE_DISPATCH
        };
        var desc = new D3D12_COMMAND_SIGNATURE_DESC {
            ByteStride = 3 * sizeof(uint),
            NumArgumentDescs = 1,
            pArgumentDescs = &dispatch
        };
        var iid = ID3D12CommandSignature.Iid;
        void* signature;
        Check(source.Pointer->CreateCommandSignature(&desc, null, &iid, &signature));
        return ComPtr<ID3D12CommandSignature>.Attach((ID3D12CommandSignature*)signature);
    }

    public static void DispatchIndirect(ComPtr<ID3D12GraphicsCommandList> commands,
        ComPtr<ID3D12CommandSignature> signature, ComPtr<ID3D12Resource> groups, ulong byteOffset = 0)
    {
        using var list = commands.Borrow();
        using var dispatch = signature.Borrow();
        using var args = groups.Borrow();
        list.Pointer->ExecuteIndirect(dispatch.Pointer, 1, args.Pointer, byteOffset, null, 0);
    }

    public static void Dispatch(ComPtr<ID3D12GraphicsCommandList> commands, Grid groups)
        => Dispatch(commands, groups.X, groups.Y, groups.Z);

    public static void Dispatch(ComPtr<ID3D12GraphicsCommandList> commands, uint x, uint y = 1, uint z = 1)
    {
        using var list = commands.Borrow();
        list.Pointer->Dispatch(x, y, z);
    }

    public static void SetComputeRootSignature(
        ComPtr<ID3D12GraphicsCommandList> commands,
        ComPtr<ID3D12RootSignature> signature)
    {
        using var list = commands.Borrow();
        using var root = signature.Borrow();
        list.Pointer->SetComputeRootSignature(root.Pointer);
    }

    /// <summary>Writes whole DWORDs. The selected root parameter must cover this range.</summary>
    public static void PushConstants<T>(
        ComPtr<ID3D12GraphicsCommandList> commands,
        uint index,
        in T value,
        uint dwordOffset = 0) where T : unmanaged
    {
        using var list = commands.Borrow();
        var count = ConstantCount<T>(dwordOffset);
        fixed (T* data = &value) {
            list.Pointer->SetComputeRoot32BitConstants(index, count, data, dwordOffset);
        }
    }

    private static uint ConstantCount<T>(uint dwordOffset) where T : unmanaged
    {
        if (sizeof(T) % sizeof(uint) != 0)
            throw new ArgumentException("Root constants must occupy whole DWORDs.", nameof(T));
        var count = (uint)sizeof(T) / sizeof(uint);
        if (count > 64 || dwordOffset > 64 - count)
            throw new ArgumentOutOfRangeException(nameof(dwordOffset), "Root constants exceed the 64 DWORD limit.");
        return count;
    }

    public static void SetComputeRootConstantBufferView(
        ComPtr<ID3D12GraphicsCommandList> commands, uint index, ulong address)
    {
        using var list = commands.Borrow();
        list.Pointer->SetComputeRootConstantBufferView(index, address);
    }

    public static void SetComputeRootShaderResourceView(
        ComPtr<ID3D12GraphicsCommandList> commands, uint index, ulong address)
    {
        using var list = commands.Borrow();
        list.Pointer->SetComputeRootShaderResourceView(index, address);
    }

    public static void SetComputeRootUnorderedAccessView(
        ComPtr<ID3D12GraphicsCommandList> commands, uint index, ulong address)
    {
        using var list = commands.Borrow();
        list.Pointer->SetComputeRootUnorderedAccessView(index, address);
    }
}
