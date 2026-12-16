#if !BROWSER
using System.Buffers;

namespace Sia.WebGPU;

public static partial class Wgpu
{
    private const WGPUBufferUsage k_UploadBufferUsage =
        WGPUBufferUsage.Storage | WGPUBufferUsage.Vertex | WGPUBufferUsage.Index |
        WGPUBufferUsage.CopySrc | WGPUBufferUsage.CopyDst;

    /// <summary>
    /// Features to enable when requesting a device for asynchronous uploads.
    /// An empty array requires single-threaded device access. D3D12 sharing
    /// requires the two additional shared memory and fence features.
    /// </summary>
    public static WGPUFeatureName[] GetBufferFeatures(WgpuHandle<WGPUAdapter> adapter)
    {
        if (!HasFeature(adapter, WGPUFeatureName.ImplicitDeviceSynchronization)) return [];

        if (OperatingSystem.IsWindows() &&
            HasFeature(adapter, WGPUFeatureName.SharedBufferMemoryD3D12Resource) &&
            HasFeature(adapter, WGPUFeatureName.SharedFenceDXGISharedHandle)) {
            return [
                WGPUFeatureName.ImplicitDeviceSynchronization,
                WGPUFeatureName.SharedBufferMemoryD3D12Resource,
                WGPUFeatureName.SharedFenceDXGISharedHandle,
            ];
        }

        return [WGPUFeatureName.ImplicitDeviceSynchronization];
    }

    /// <summary>
    /// Fill a mapped storage, vertex and index buffer on a device with implicit synchronization.
    /// Finish all writes and release every pin before the callback completes, including on cancellation.
    /// The memory expires when the callback completes. A failed upload discards the buffer.
    /// Keep the instance and device alive until the upload and all buffer uses finish.
    /// </summary>
    public static async ValueTask<WgpuBufferLease> CreateMappedBufferAsync<TState>(
        WgpuHandle<WGPUDevice> device,
        int byteLength,
        TState state,
        Func<TState, Memory<byte>, CancellationToken, ValueTask> fill,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fill);
        ValidateBufferLength(byteLength);
        cancellationToken.ThrowIfCancellationRequested();
        if (!HasFeature(device, WGPUFeatureName.ImplicitDeviceSynchronization)) {
            throw new NotSupportedException("A device with implicit synchronization is required.");
        }

        unsafe { WgpuUnsafe.wgpuDeviceAddRef(device.Pointer); }
        WgpuHandle<WGPUBuffer> buffer = default;
        try {
            var descriptor = WGPUBufferDescriptor.Default;
            descriptor.Usage = k_UploadBufferUsage;
            descriptor.Size = (ulong)byteLength;
            descriptor.MappedAtCreation = WgpuConstants.True;
            buffer = await CreateCheckedBufferAsync(device, descriptor).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();
            if (IsDeviceLost(device)) throw new WgpuException("The device was lost before upload.");

            using (var mapping = new BufferMapping(buffer, byteLength)) {
                await fill(state, mapping.Memory, cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            UnmapBuffer(buffer);
            if (IsDeviceLost(device)) throw new WgpuException("The device was lost during upload.");

            return new WgpuBufferLease(Move(ref buffer));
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
        private readonly int _byteLength;
        private byte* _address;

        public BufferMapping(WgpuHandle<WGPUBuffer> buffer, int byteLength)
        {
            _byteLength = byteLength;
            _address = (byte*)WgpuUnsafe.wgpuBufferGetMappedRange(buffer.Pointer, 0, (nuint)byteLength);
            if (_address == null) throw new WgpuException("WebGPU could not map the upload buffer.");
        }

        public override Span<byte> GetSpan()
        {
            ObjectDisposedException.ThrowIf(_address == null, this);
            return new(_address, _byteLength);
        }

        public override MemoryHandle Pin(int elementIndex = 0)
        {
            ObjectDisposedException.ThrowIf(_address == null, this);
            if ((uint)elementIndex > (uint)_byteLength) {
                throw new ArgumentOutOfRangeException(nameof(elementIndex));
            }
            return new(_address + elementIndex);
        }

        public override void Unpin() { }

        protected override void Dispose(bool disposing) => _address = null;
    }
}
#endif
