namespace Sia.D3D12;

public static unsafe partial class Dx12
{
    public static ComPtr<ID3D12CommandAllocator> CreateCommandAllocator(
        ComPtr<ID3D12Device> device,
        D3D12_COMMAND_LIST_TYPE type = D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT)
    {
        using var source = device.Borrow();
        var iid = ID3D12CommandAllocator.Iid;
        void* allocator;
        Check(source.Pointer->CreateCommandAllocator(type, &iid, &allocator));
        return ComPtr<ID3D12CommandAllocator>.Attach((ID3D12CommandAllocator*)allocator);
    }

    public static ComPtr<ID3D12GraphicsCommandList> CreateCommandList(
        ComPtr<ID3D12Device> device,
        ComPtr<ID3D12CommandAllocator> allocator,
        D3D12_COMMAND_LIST_TYPE type = D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT,
        ComPtr<ID3D12PipelineState>? initialState = null,
        uint nodeMask = 0)
    {
        using var source = device.Borrow();
        using var memory = allocator.Borrow();
        using var state = initialState is null ? default : initialState.Borrow();
        var iid = ID3D12GraphicsCommandList.Iid;
        void* commands;
        Check(source.Pointer->CreateCommandList(nodeMask, type, memory.Pointer, state.Pointer, &iid, &commands));
        return ComPtr<ID3D12GraphicsCommandList>.Attach((ID3D12GraphicsCommandList*)commands);
    }

    public static void Close(ComPtr<ID3D12GraphicsCommandList> commands)
    {
        using var list = commands.Borrow();
        Check(list.Pointer->Close());
    }

    /// <summary>Reset only after the GPU has completed all uses of this allocator.</summary>
    public static void Reset(ComPtr<ID3D12CommandAllocator> allocator)
    {
        using var memory = allocator.Borrow();
        Check(memory.Pointer->Reset());
    }

    public static void Reset(
        ComPtr<ID3D12GraphicsCommandList> commands,
        ComPtr<ID3D12CommandAllocator> allocator,
        ComPtr<ID3D12PipelineState>? initialState = null)
    {
        using var list = commands.Borrow();
        using var memory = allocator.Borrow();
        using var state = initialState is null ? default : initialState.Borrow();
        Check(list.Pointer->Reset(memory.Pointer, state.Pointer));
    }

    public static void SetPipelineState(
        ComPtr<ID3D12GraphicsCommandList> commands,
        ComPtr<ID3D12PipelineState> pipeline)
    {
        using var list = commands.Borrow();
        using var state = pipeline.Borrow();
        list.Pointer->SetPipelineState(state.Pointer);
    }
}
