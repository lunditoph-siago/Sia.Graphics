namespace Sia.D3D12;

public static unsafe partial class Dx12
{
    internal static bool SupportsTearing(ComPtr<IDXGIFactory4> factory)
    {
        using var source = factory.Borrow();
        var iid = IDXGIFactory5.Iid;
        void* result;
        if (((IUnknown*)source.Pointer)->QueryInterface(&iid, &result) < 0) return false;
        using var owner = ComPtr<IDXGIFactory5>.Attach((IDXGIFactory5*)result);
        using var query = owner.Borrow();
        var supported = 0;
        return query.Pointer->CheckFeatureSupport(DXGI_FEATURE.DXGI_FEATURE_PRESENT_ALLOW_TEARING,
            &supported, sizeof(int)) >= 0 && supported != 0;
    }

    public static void MakeWindowAssociation(ComPtr<IDXGIFactory4> factory, nint window, uint flags)
    {
        using var source = factory.Borrow();
        Check(source.Pointer->MakeWindowAssociation(window, flags));
    }

    public static ComPtr<IDXGISwapChain3> CreateSwapChainForHwnd(
        ComPtr<IDXGIFactory4> factory,
        ComPtr<ID3D12CommandQueue> queue,
        nint window,
        in DXGI_SWAP_CHAIN_DESC1 descriptor)
    {
        ArgumentOutOfRangeException.ThrowIfZero(window);
        using var source = factory.Borrow();
        using var target = queue.Borrow();
        IDXGISwapChain1* pointer;
        fixed (DXGI_SWAP_CHAIN_DESC1* desc = &descriptor) {
            Check(source.Pointer->CreateSwapChainForHwnd((IUnknown*)target.Pointer, window, desc, null, null, &pointer));
        }
        using var chain = ComPtr<IDXGISwapChain1>.Attach(pointer);
        return chain.QueryInterface<IDXGISwapChain3>();
    }

    public static uint GetCurrentBackBufferIndex(ComPtr<IDXGISwapChain3> swapChain)
    {
        using var chain = swapChain.Borrow();
        return chain.Pointer->GetCurrentBackBufferIndex();
    }

    public static ComPtr<ID3D12Resource> GetBuffer(ComPtr<IDXGISwapChain3> swapChain, uint index)
    {
        using var chain = swapChain.Borrow();
        var iid = ID3D12Resource.Iid;
        void* resource;
        Check(chain.Pointer->GetBuffer(index, &iid, &resource));
        return ComPtr<ID3D12Resource>.Attach((ID3D12Resource*)resource);
    }

    /// <summary>Release all references to the previous buffers before resizing.</summary>
    public static void ResizeBuffers(
        ComPtr<IDXGISwapChain3> swapChain,
        uint width,
        uint height,
        uint count = 0,
        DXGI_FORMAT format = DXGI_FORMAT.DXGI_FORMAT_UNKNOWN,
        uint flags = 0)
    {
        using var chain = swapChain.Borrow();
        Check(chain.Pointer->ResizeBuffers(count, width, height, format, flags));
    }

    /// <summary>Returns the DXGI status including occlusion and nonblocking retry results.</summary>
    public static int Present(ComPtr<IDXGISwapChain3> swapChain, uint syncInterval = 1, uint flags = 0)
    {
        using var chain = swapChain.Borrow();
        var result = chain.Pointer->Present(syncInterval, flags);
        if (result != unchecked((int)0x887A000A)) Check(result); // DXGI_ERROR_WAS_STILL_DRAWING
        return result;
    }
}
