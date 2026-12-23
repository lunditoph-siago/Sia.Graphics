namespace Sia.D3D12;

public static unsafe partial class Dx12
{
    public static ComPtr<ID3D12Fence> CreateFence(
        ComPtr<ID3D12Device> device,
        ulong initialValue = 0,
        D3D12_FENCE_FLAGS flags = 0)
    {
        using var source = device.Borrow();
        var iid = ID3D12Fence.Iid;
        void* fence;
        Check(source.Pointer->CreateFence(initialValue, flags, &iid, &fence));
        return ComPtr<ID3D12Fence>.Attach((ID3D12Fence*)fence);
    }

    public static void EnqueueSignal(ComPtr<ID3D12CommandQueue> queue, ComPtr<ID3D12Fence> fence, ulong value)
    {
        using var target = queue.Borrow();
        using var point = fence.Borrow();
        Check(target.Pointer->Signal(point.Pointer, value));
    }

    public static void Signal(ComPtr<ID3D12Fence> fence, ulong value)
    {
        using var point = fence.Borrow();
        Check(point.Pointer->Signal(value));
    }

    /// <summary>Enqueues a wait on the GPU timeline. The calling thread continues immediately.</summary>
    public static void EnqueueWait(ComPtr<ID3D12CommandQueue> queue, ComPtr<ID3D12Fence> fence, ulong value)
    {
        using var target = queue.Borrow();
        using var point = fence.Borrow();
        Check(target.Pointer->Wait(point.Pointer, value));
    }

    /// <summary>Blocks the calling thread until completion. A null event requests a synchronous wait.</summary>
    public static void Wait(ComPtr<ID3D12Fence> fence, ulong value)
    {
        using var point = fence.Borrow();
        Check(point.Pointer->SetEventOnCompletion(value, 0));
        CheckCompletion(point.Pointer);
    }

    public static ulong GetCompletedValue(ComPtr<ID3D12Fence> fence)
    {
        using var point = fence.Borrow();
        return CheckCompletion(point.Pointer);
    }

    internal static void SetEventOnCompletion(ComPtr<ID3D12Fence> fence, ulong value, EventWaitHandle signal)
    {
        using var point = fence.Borrow();
        var handle = signal.SafeWaitHandle;
        var held = false;
        try {
            handle.DangerousAddRef(ref held);
            Check(point.Pointer->SetEventOnCompletion(value, handle.DangerousGetHandle()));
        }
        finally {
            if (held) handle.DangerousRelease();
        }
    }

    private static ulong CheckCompletion(ID3D12Fence* fence)
    {
        var value = fence->GetCompletedValue();
        if (value == ulong.MaxValue) Check(unchecked((int)0x887A0005)); // DXGI_ERROR_DEVICE_REMOVED
        return value;
    }
}
