#if !BROWSER
using System.Buffers;
using System.Runtime.InteropServices;

namespace Sia.WebGPU;

public static partial class Wgpu
{
    private const WGPUBufferUsage UploadUsage = WGPUBufferUsage.Storage | WGPUBufferUsage.Vertex |
        WGPUBufferUsage.Index | WGPUBufferUsage.CopySrc | WGPUBufferUsage.CopyDst;

    /// <summary>
    /// Features to enable when requesting a device for asynchronous uploads.
    /// An empty array requires single-threaded device access. D3D12 sharing
    /// requires the two additional shared memory and fence features.
    /// </summary>
    public static unsafe WGPUFeatureName[] GetBufferFeatures(WgpuHandle<WGPUAdapter> adapter)
    {
        var pointer = GetPointer(adapter);
        var features = stackalloc WGPUFeatureName[3];
        try {
            var count = WgpuUnsafe.siaWgpuGetBufferFeatures(pointer, features);
            return new ReadOnlySpan<WGPUFeatureName>(features, count).ToArray();
        }
        catch (EntryPointNotFoundException) {
            return [];
        }
    }

    /// <summary>
    /// Borrow the ID3D12Device while the WebGPU device is alive.
    /// Returns false if the device cannot import shared buffers.
    /// </summary>
    public static unsafe bool TryGetD3D12Device(WgpuHandle<WGPUDevice> device, out nint d3d12Device)
    {
        var pointer = GetPointer(device);
        d3d12Device = 0;
        if (!OperatingSystem.IsWindows()) return false;
        try {
            d3d12Device = WgpuUnsafe.siaWgpuGetD3D12Device(pointer);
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
    public static unsafe WgpuBufferLease ImportD3D12Buffer(
        WgpuHandle<WGPUDevice> device, nint resource, int byteLength)
    {
        var pointer = GetPointer(device);
        if (resource == 0) throw new ArgumentNullException(nameof(resource));
        ValidateBufferLength(byteLength);
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        return new WgpuBufferLease(pointer, resource, (ulong)byteLength, UploadUsage);
    }

    /// <summary>
    /// Fill a mapped storage, vertex and index buffer on a device with implicit synchronization.
    /// Finish all writes and release every pin before the callback completes, including on cancellation.
    /// The memory expires when the callback completes. A failed upload discards the buffer.
    /// </summary>
    public static async ValueTask<WgpuBufferLease> CreateMappedBufferAsync<TState>(
        WgpuHandle<WGPUDevice> device, int byteLength, TState state,
        Func<TState, Memory<byte>, CancellationToken, ValueTask> fill,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fill);
        ValidateBufferLength(byteLength);
        cancellationToken.ThrowIfCancellationRequested();
        unsafe {
            var pointer = GetPointer(device);
            if (WgpuUnsafe.siaWgpuCanUpload(pointer, null) == 0) {
                throw new NotSupportedException("A live device with implicit synchronization is required.");
            }
            WgpuUnsafe.wgpuDeviceAddRef(pointer);
        }

        WgpuHandle<WGPUBuffer> buffer = default;
        try {
            var descriptor = WGPUBufferDescriptor.Default;
            descriptor.Usage = UploadUsage;
            descriptor.Size = (ulong)byteLength;
            descriptor.MappedAtCreation = 1;
            buffer = CreateBuffer(device, descriptor);
            using (var mapping = new BufferMapping(device, buffer, byteLength)) {
                await fill(state, mapping.Memory, cancellationToken).ConfigureAwait(false);
            }
            cancellationToken.ThrowIfCancellationRequested();
            UnmapBuffer(buffer);
            unsafe {
                if (WgpuUnsafe.siaWgpuCanUpload(device.Pointer, buffer.Pointer) == 0) {
                    throw new WgpuException("The device was lost during upload.");
                }
            }

            var lease = new WgpuBufferLease(buffer);
            buffer = default;
            return lease;
        }
        finally {
            if (!buffer.IsNull) {
                DestroyBuffer(buffer);
                Release(ref buffer);
            }
            Release(ref device);
        }
    }

    private static void ValidateBufferLength(int byteLength)
    {
        if (byteLength <= 0 || byteLength % 4 != 0) {
            throw new ArgumentOutOfRangeException(nameof(byteLength), "Expected a positive multiple of four bytes.");
        }
    }

    private sealed unsafe class BufferMapping : MemoryManager<byte>
    {
        private readonly int _size;
        private byte* _address;

        public BufferMapping(WgpuHandle<WGPUDevice> device, WgpuHandle<WGPUBuffer> buffer, int size)
        {
            _size = size;
            if (WgpuUnsafe.siaWgpuCanUpload(device.Pointer, buffer.Pointer) != 0) {
                _address = (byte*)WgpuUnsafe.wgpuBufferGetMappedRange(buffer.Pointer, 0, (nuint)size);
            }
            if (_address == null) throw new WgpuException("WebGPU could not map the upload buffer.");
        }

        public override Span<byte> GetSpan()
        {
            ObjectDisposedException.ThrowIf(_address == null, this);
            return new(_address, _size);
        }

        public override MemoryHandle Pin(int elementIndex = 0)
        {
            ObjectDisposedException.ThrowIf(_address == null, this);
            if ((uint)elementIndex > (uint)_size) throw new ArgumentOutOfRangeException(nameof(elementIndex));
            return new(_address + elementIndex);
        }

        public override void Unpin() { }

        protected override void Dispose(bool disposing) => _address = null;
    }
}

public static unsafe partial class WgpuUnsafe
{
    private const string NativeLibraryName = "wgpu_native";

    [DllImport(NativeLibraryName, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int siaWgpuGetBufferFeatures(WGPUAdapter* adapter, WGPUFeatureName* features);

    [DllImport(NativeLibraryName, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int siaWgpuCanUpload(WGPUDevice* device, WGPUBuffer* buffer);

    [DllImport(NativeLibraryName, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    internal static extern nint siaWgpuGetD3D12Device(WGPUDevice* device);

    [DllImport(NativeLibraryName, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    internal static extern nint siaWgpuImportD3D12Buffer(
        WGPUDevice* device, nint resource, ulong size, WGPUBufferUsage usage, out nint buffer);

    [DllImport(NativeLibraryName, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int siaWgpuEndBufferAccess(nint memory, WGPUBuffer* buffer);
}
#endif
