#if !BROWSER
using System.Runtime.InteropServices;

namespace Sia.WebGPU;

public static unsafe partial class Wgpu
{
    private static bool CanShareD3D12Buffers(WgpuHandle<WGPUDevice> device) =>
        OperatingSystem.IsWindows() &&
        HasFeature(device, WGPUFeatureName.ImplicitDeviceSynchronization) &&
        HasFeature(device, WGPUFeatureName.SharedBufferMemoryD3D12Resource) &&
        HasFeature(device, WGPUFeatureName.SharedFenceDXGISharedHandle);

    /// <summary>
    /// Borrow the ID3D12Device while the WebGPU device is alive.
    /// Returns false if the device cannot import shared buffers.
    /// </summary>
    public static bool TryGetD3D12Device(
        WgpuHandle<WGPUDevice> device,
        out nint d3d12Device)
    {
        d3d12Device = 0;
        if (!CanShareD3D12Buffers(device) || IsDeviceLost(device)) return false;

        try {
            d3d12Device = WgpuUnsafe.siaWgpuGetD3D12Device(device.Pointer);
            return d3d12Device != 0;
        }
        catch (EntryPointNotFoundException) {
            return false;
        }
    }

    /// <summary>
    /// Begin exclusive WebGPU access to an initialized, UAV-capable ID3D12Resource
    /// in COMMON state on the same device. Finish all external writes before calling.
    /// The caller retains its COM reference and must never reuse the resource externally.
    /// </summary>
    public static WgpuBufferLease ImportD3D12Buffer(
        WgpuHandle<WGPUDevice> device,
        nint resource,
        int byteLength)
    {
        if (resource == 0) throw new ArgumentNullException(nameof(resource));
        ValidateBufferLength(byteLength);
        if (!CanShareD3D12Buffers(device)) {
            throw new NotSupportedException("D3D12 buffer sharing is unavailable.");
        }

        var memory = WgpuHandle<WGPUSharedBufferMemory>.FromPointer(
            WgpuUnsafe.siaWgpuImportD3D12Resource(device.Pointer, resource));
        return new WgpuBufferLease(memory, (ulong)byteLength, k_UploadBufferUsage);
    }
}

public static unsafe partial class WgpuUnsafe
{
    private const string k_NativeLibraryName = "wgpu_native";

    [DllImport(k_NativeLibraryName, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    internal static extern nint siaWgpuGetD3D12Device(WGPUDevice* device);

    [DllImport(k_NativeLibraryName, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    internal static extern WGPUSharedBufferMemory* siaWgpuImportD3D12Resource(
        WGPUDevice* device,
        nint resource);
}
#endif
