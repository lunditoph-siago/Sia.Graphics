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
    internal WgpuBufferLease(
        WgpuHandle<WGPUSharedBufferMemory> memory,
        ulong byteLength,
        WGPUBufferUsage usage)
    {
        WgpuHandle<WGPUBuffer> buffer = default;
        try {
            buffer = CreateSharedBuffer(memory, byteLength, usage);
            BeginAccess(memory, buffer);
            _buffer = buffer.Handle;
            _memory = memory;
        }
        catch {
            Wgpu.Release(ref buffer);
            Wgpu.Release(ref memory);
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
            if (!_memory.IsNull) EndAccess(_memory, buffer);
        }
        finally {
            Wgpu.Release(ref buffer);
            Wgpu.Release(ref _memory);
        }
    }

    private static WgpuHandle<WGPUBuffer> CreateSharedBuffer(
        WgpuHandle<WGPUSharedBufferMemory> memory,
        ulong byteLength,
        WGPUBufferUsage usage)
    {
        if (WgpuUnsafe.wgpuSharedBufferMemoryIsDeviceLost(memory.Pointer) != 0) {
            throw new WgpuException("The shared buffer device was lost.");
        }

        var properties = WGPUSharedBufferMemoryProperties.Default;
        var status = WgpuUnsafe.wgpuSharedBufferMemoryGetProperties(memory.Pointer, &properties);
        if (status != WGPUStatus.Success ||
            properties.Size != byteLength ||
            (properties.Usage & usage) != usage) {
            throw new WgpuException("Incompatible shared buffer memory.");
        }

        var descriptor = WGPUBufferDescriptor.Default;
        descriptor.Size = byteLength;
        descriptor.Usage = usage;
        return WgpuHandle<WGPUBuffer>.FromPointer(
            WgpuUnsafe.wgpuSharedBufferMemoryCreateBuffer(memory.Pointer, &descriptor));
    }

    private static void BeginAccess(
        WgpuHandle<WGPUSharedBufferMemory> memory,
        WgpuHandle<WGPUBuffer> buffer)
    {
        var descriptor = WGPUSharedBufferMemoryBeginAccessDescriptor.Default;
        descriptor.Initialized = WgpuConstants.True;
        var status = WgpuUnsafe.wgpuSharedBufferMemoryBeginAccess(memory.Pointer, buffer.Pointer, &descriptor);
        if (status != WGPUStatus.Success) {
            throw new WgpuException("Dawn failed to begin shared buffer access.");
        }
    }

    private static void EndAccess(
        WgpuHandle<WGPUSharedBufferMemory> memory,
        WgpuHandle<WGPUBuffer> buffer)
    {
        // One-way handoff. No external writer will wait on the outgoing fences.
        var state = WGPUSharedBufferMemoryEndAccessState.Default;
        var status = WgpuUnsafe.wgpuSharedBufferMemoryEndAccess(memory.Pointer, buffer.Pointer, &state);
        WgpuUnsafe.wgpuSharedBufferMemoryEndAccessStateFreeMembers(state);
        if (status != WGPUStatus.Success) {
            throw new WgpuException("Dawn failed to end shared buffer access.");
        }
    }
}
#endif
