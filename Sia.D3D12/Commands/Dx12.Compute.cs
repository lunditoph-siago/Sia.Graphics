using Sia.Graphics;

namespace Sia.D3D12;

public static unsafe partial class Dx12
{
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
