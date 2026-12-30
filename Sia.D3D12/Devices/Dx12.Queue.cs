namespace Sia.D3D12;

public static unsafe partial class Dx12
{
    public static ComPtr<ID3D12CommandQueue> CreateCommandQueue(
        ComPtr<ID3D12Device> device,
        D3D12_COMMAND_LIST_TYPE type = D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT)
        => CreateCommandQueue(device, new D3D12_COMMAND_QUEUE_DESC { Type = type });

    public static ComPtr<ID3D12CommandQueue> CreateCommandQueue(
        ComPtr<ID3D12Device> device,
        in D3D12_COMMAND_QUEUE_DESC descriptor)
    {
        using var source = device.Borrow();
        var iid = ID3D12CommandQueue.Iid;
        void* queue;
        fixed (D3D12_COMMAND_QUEUE_DESC* desc = &descriptor) {
            Check(source.Pointer->CreateCommandQueue(desc, &iid, &queue));
        }
        return ComPtr<ID3D12CommandQueue>.Attach((ID3D12CommandQueue*)queue);
    }

    public static void ExecuteCommandList(
        ComPtr<ID3D12CommandQueue> queue,
        ComPtr<ID3D12GraphicsCommandList> commands)
    {
        using var target = queue.Borrow();
        using var list = commands.Borrow();
        var pointer = (ID3D12CommandList*)list.Pointer;
        target.Pointer->ExecuteCommandLists(1, &pointer);
    }

    public static void ExecuteCommandLists(
        ComPtr<ID3D12CommandQueue> queue,
        scoped ReadOnlySpan<ComPtr<ID3D12GraphicsCommandList>> lists)
    {
        using var target = queue.Borrow();
        if (lists.IsEmpty) return;
        var pointers = lists.Length <= 64 ? stackalloc nint[lists.Length] : new nint[lists.Length].AsSpan();
        var count = 0;
        try {
            foreach (var list in lists) {
                using var item = list.Borrow();
                item.Pointer->AddRef();
                pointers[count++] = (nint)item.Pointer;
            }
            fixed (nint* data = pointers) {
                target.Pointer->ExecuteCommandLists((uint)count, (ID3D12CommandList**)data);
            }
        }
        finally {
            while (count != 0) ((ID3D12CommandList*)pointers[--count])->Release();
        }
    }

    public static ulong GetTimestampFrequency(ComPtr<ID3D12CommandQueue> queue)
    {
        using var source = queue.Borrow();
        ulong frequency;
        Check(source.Pointer->GetTimestampFrequency(&frequency));
        return frequency;
    }
}
