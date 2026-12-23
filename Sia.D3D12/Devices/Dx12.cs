using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace Sia.D3D12;

public static unsafe partial class Dx12
{
    internal static void Check(int result)
    {
        if (result < 0) Marshal.ThrowExceptionForHR(result, -1);
    }

    public static ComPtr<IDXGIFactory4> CreateFactory(uint flags = 0)
    {
        var iid = IDXGIFactory4.Iid;
        void* factory;
        Check(D3D12Unsafe.CreateDXGIFactory2(flags, &iid, &factory));
        return ComPtr<IDXGIFactory4>.Attach((IDXGIFactory4*)factory);
    }

    public static bool TryGetAdapter(
        ComPtr<IDXGIFactory4> factory,
        uint index,
        [NotNullWhen(true)] out ComPtr<IDXGIAdapter1>? adapter)
    {
        using var source = factory.Borrow();
        IDXGIAdapter1* pointer;
        var result = source.Pointer->EnumAdapters1(index, &pointer);
        if (result == unchecked((int)0x887A0002)) { // DXGI_ERROR_NOT_FOUND
            adapter = null;
            return false;
        }
        Check(result);
        adapter = ComPtr<IDXGIAdapter1>.Attach(pointer);
        return true;
    }

    public static ComPtr<IDXGIAdapter1> GetWarpAdapter(ComPtr<IDXGIFactory4> factory)
    {
        using var source = factory.Borrow();
        var iid = IDXGIAdapter1.Iid;
        void* adapter;
        Check(source.Pointer->EnumWarpAdapter(&iid, &adapter));
        return ComPtr<IDXGIAdapter1>.Attach((IDXGIAdapter1*)adapter);
    }

    public static ComPtr<ID3D12Device> CreateDevice(
        ComPtr<IDXGIAdapter1>? adapter = null,
        D3D_FEATURE_LEVEL minimumFeatureLevel = D3D_FEATURE_LEVEL.D3D_FEATURE_LEVEL_11_0)
    {
        using var source = adapter is null ? default : adapter.Borrow();
        var iid = ID3D12Device.Iid;
        void* device;
        Check(D3D12Unsafe.D3D12CreateDevice((IUnknown*)source.Pointer, minimumFeatureLevel, &iid, &device));
        return ComPtr<ID3D12Device>.Attach((ID3D12Device*)device);
    }

    public static uint GetNodeCount(ComPtr<ID3D12Device> device)
    {
        using var source = device.Borrow();
        return source.Pointer->GetNodeCount();
    }

    public static int GetDeviceRemovedReason(ComPtr<ID3D12Device> device)
    {
        using var source = device.Borrow();
        return source.Pointer->GetDeviceRemovedReason();
    }
}
