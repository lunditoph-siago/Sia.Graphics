namespace Sia.D3D12;

public static unsafe partial class Dx12
{
    public static ComPtr<ID3D12DescriptorHeap> CreateDescriptorHeap(
        ComPtr<ID3D12Device> device,
        in D3D12_DESCRIPTOR_HEAP_DESC descriptor)
    {
        using var source = device.Borrow();
        var iid = ID3D12DescriptorHeap.Iid;
        void* heap;
        fixed (D3D12_DESCRIPTOR_HEAP_DESC* desc = &descriptor) {
            Check(source.Pointer->CreateDescriptorHeap(desc, &iid, &heap));
        }
        return ComPtr<ID3D12DescriptorHeap>.Attach((ID3D12DescriptorHeap*)heap);
    }

    public static D3D12_CPU_DESCRIPTOR_HANDLE GetCpuDescriptorHandleForHeapStart(ComPtr<ID3D12DescriptorHeap> heap)
    {
        using var source = heap.Borrow();
        D3D12_CPU_DESCRIPTOR_HANDLE start;
        source.Pointer->GetCPUDescriptorHandleForHeapStart(&start);
        return start;
    }

    public static uint GetDescriptorHandleIncrementSize(ComPtr<ID3D12Device> device, D3D12_DESCRIPTOR_HEAP_TYPE type)
    {
        using var source = device.Borrow();
        return source.Pointer->GetDescriptorHandleIncrementSize(type);
    }

    public static void CreateRenderTargetView(
        ComPtr<ID3D12Device> device,
        ComPtr<ID3D12Resource> resource,
        D3D12_CPU_DESCRIPTOR_HANDLE destination,
        D3D12_RENDER_TARGET_VIEW_DESC? descriptor = null)
    {
        ArgumentOutOfRangeException.ThrowIfZero(destination.ptr);
        using var source = device.Borrow();
        using var target = resource.Borrow();
        var desc = descriptor.GetValueOrDefault();
        source.Pointer->CreateRenderTargetView(target.Pointer, descriptor.HasValue ? &desc : null, destination);
    }
}
