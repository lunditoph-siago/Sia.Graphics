#if !BROWSER
namespace Sia.WebGPU;

/// <summary>
/// Owns one buffer and any shared access. Keep the device alive and dispose
/// the lease after submitting the last command that references the buffer.
/// </summary>
public sealed unsafe class WgpuBufferLease : IDisposable
{
    private readonly nint _memory;
    private nint _buffer;

    internal WgpuBufferLease(WgpuHandle<WGPUBuffer> buffer) => _buffer = buffer.Handle;

    internal WgpuBufferLease(WGPUDevice* device, nint resource, ulong size, WGPUBufferUsage usage)
    {
        _memory = WgpuUnsafe.siaWgpuImportD3D12Buffer(device, resource, size, usage, out _buffer);
        if (_memory == 0) throw new WgpuException("Dawn rejected the shared D3D12 buffer.");
    }

    /// <summary>Borrowed until disposal. Never release or destroy this handle separately.</summary>
    public WgpuHandle<WGPUBuffer> Handle
    {
        get {
            var buffer = Volatile.Read(ref _buffer);
            ObjectDisposedException.ThrowIf(buffer == 0, this);
            return new(buffer);
        }
    }

    public void Dispose()
    {
        var buffer = new WgpuHandle<WGPUBuffer>(Interlocked.Exchange(ref _buffer, 0));
        if (buffer.IsNull) return;
        try {
            if (_memory != 0 && WgpuUnsafe.siaWgpuEndBufferAccess(_memory, buffer.Pointer) == 0) {
                throw new WgpuException("Dawn failed to end shared buffer access.");
            }
        }
        finally {
            Wgpu.Release(ref buffer);
        }
    }
}
#endif
