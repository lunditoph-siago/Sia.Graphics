#if !BROWSER
namespace Sia.WebGPU;

/// <summary>
/// Owns one buffer and any shared access. Keep the device alive and dispose
/// the lease after submitting the last command that references the buffer.
/// </summary>
public sealed unsafe class WgpuBufferLease : IDisposable
{
    private WgpuHandle<WGPUSharedBufferMemory> _memory;
    private nint _buffer;

    internal WgpuBufferLease(WgpuHandle<WGPUBuffer> buffer) => _buffer = buffer.Handle;

    // Takes ownership of the imported memory even when buffer creation fails.
    internal WgpuBufferLease(WgpuHandle<WGPUSharedBufferMemory> memory, ulong size, WGPUBufferUsage usage)
    {
        _memory = memory;
        WgpuHandle<WGPUBuffer> buffer = default;
        try {
            var properties = WGPUSharedBufferMemoryProperties.Default;
            if (WgpuUnsafe.wgpuSharedBufferMemoryIsDeviceLost(memory.Pointer) != 0 ||
                WgpuUnsafe.wgpuSharedBufferMemoryGetProperties(memory.Pointer, &properties) != WGPUStatus.Success ||
                properties.Size != size || (properties.Usage & usage) != usage) {
                throw new WgpuException("Incompatible shared buffer memory.");
            }

            var descriptor = WGPUBufferDescriptor.Default;
            descriptor.Size = size;
            descriptor.Usage = usage;
            buffer = WgpuHandle<WGPUBuffer>.FromPointer(
                WgpuUnsafe.wgpuSharedBufferMemoryCreateBuffer(memory.Pointer, &descriptor));
            var begin = WGPUSharedBufferMemoryBeginAccessDescriptor.Default;
            begin.Initialized = WgpuConstants.True;
            if (WgpuUnsafe.wgpuSharedBufferMemoryBeginAccess(memory.Pointer, buffer.Pointer, &begin) != WGPUStatus.Success) {
                throw new WgpuException("Dawn failed to begin shared buffer access.");
            }
            _buffer = buffer.Handle;
        }
        catch {
            Wgpu.Release(ref buffer);
            Wgpu.Release(ref _memory);
            throw;
        }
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
            if (_memory.IsNull) return;
            // One-way handoff. No external writer will wait on the outgoing fences.
            var end = WGPUSharedBufferMemoryEndAccessState.Default;
            var status = WgpuUnsafe.wgpuSharedBufferMemoryEndAccess(_memory.Pointer, buffer.Pointer, &end);
            WgpuUnsafe.wgpuSharedBufferMemoryEndAccessStateFreeMembers(end);
            if (status != WGPUStatus.Success) {
                throw new WgpuException("Dawn failed to end shared buffer access.");
            }
        }
        finally {
            Wgpu.Release(ref buffer);
            Wgpu.Release(ref _memory);
        }
    }
}
#endif
