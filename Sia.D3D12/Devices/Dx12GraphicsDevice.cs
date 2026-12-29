using Sia.Graphics;
using Sia.Shader.Layout;
using static Sia.D3D12.Native.D3D12_HEAP_TYPE;
using static Sia.D3D12.Native.D3D12_RESOURCE_FLAGS;
using static Sia.D3D12.Native.D3D12_RESOURCE_STATES;
using static Sia.D3D12.Native.DXGI_FORMAT;

namespace Sia.D3D12;

/// <summary>
/// Single direct queue. Each draw borrows its attachment in COMMON (PRESENT for
/// swap-chain buffers) and restores that state before the next command or flip.
/// </summary>
public sealed partial class Dx12GraphicsDevice
    : GraphicsDevice<ComPtr<ID3D12Resource>, ComPtr<ID3D12GraphicsCommandList>, ComPtr<ID3D12Resource>>
{
    private readonly ComPtr<ID3D12CommandQueue> _queue;
    private readonly ComPtr<ID3D12Fence> _fence;
    private ComPtr<ID3D12CommandSignature>? _dispatchSignature;
    private volatile bool _lost;

    /// <summary>Borrowed for creating pipelines and other native resources.</summary>
    public ComPtr<ID3D12Device> Device { get; }
    public override Limits Limits => new(128UL << 20, 16, 256, 65535, 65535, 65535);
    public override ShaderLimits ShaderLimits { get; } = new() {
        MaxUniformBufferBindingSize = 65536,
        MaxStorageBufferBindingSize = 128UL << 20
    };
    private bool NativeDeviceLost => _lost || Device.IsClosed || Dx12.GetDeviceRemovedReason(Device) < 0;
    public override bool IsLost => _quarantined || NativeDeviceLost;

    private bool DeviceRemoved(Exception error)
    {
        // DXGI may report removal/reset before GetDeviceRemovedReason is updated.
        if (error is DeviceLostException ||
            unchecked((uint)error.HResult) is 0x887A0005 or 0x887A0006 or 0x887A0007 or 0x887A0020)
            _lost = true;
        return NativeDeviceLost;
    }

    public static Dx12GraphicsDevice Create() => new(null);

    public static Dx12GraphicsDevice Create(ComPtr<IDXGIAdapter1> adapter) => new(adapter);

    private Dx12GraphicsDevice(ComPtr<IDXGIAdapter1>? adapter)
    {
        Device = Dx12.CreateDevice(adapter);
        try {
            _queue = Dx12.CreateCommandQueue(Device);
            _fence = Dx12.CreateFence(Device);
        }
        catch {
            _fence?.Dispose();
            _queue?.Dispose();
            Device.Dispose();
            throw;
        }
    }

    protected override ComPtr<ID3D12Resource> CreateBufferCore(in BufferDesc desc)
    {
        var heap = (desc.Usage & BufferUsage.Readback) != 0 ? D3D12_HEAP_TYPE_READBACK : D3D12_HEAP_TYPE_DEFAULT;
        var flags = (desc.Usage & BufferUsage.Storage) != 0 ? D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS : 0;
        return Dx12.CreateBuffer(Device, desc.ByteLength, heap, flags);
    }

    protected override void DestroyBufferCore(ComPtr<ID3D12Resource> buffer)
        => buffer.Dispose();

    protected override ComPtr<ID3D12Resource> CreateTextureCore(in TextureDesc desc)
    {
        if (desc.Width > 16384 || desc.Height > 16384 || desc.Layers > 2048)
            throw new ArgumentOutOfRangeException(nameof(desc), "Texture exceeds D3D12 2D array limits.");
        var attachment = (desc.Usage & TextureUsage.Attachment) != 0;
        var sampled = (desc.Usage & TextureUsage.Sampled) != 0;
        // A sampled depth texture needs a depth view and an R32_FLOAT shader view.
        var format = desc.Format == Format.Depth32Float
            ? attachment && !sampled ? DXGI_FORMAT_D32_FLOAT : DXGI_FORMAT_R32_TYPELESS
            : ViewFormat(desc.Format);
        var flags = D3D12_RESOURCE_FLAG_NONE;
        if (attachment)
            flags = desc.Format == Format.Depth32Float
                ? D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL : D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
        var heap = new D3D12_HEAP_PROPERTIES { Type = D3D12_HEAP_TYPE_DEFAULT, CreationNodeMask = 1, VisibleNodeMask = 1 };
        var resource = new D3D12_RESOURCE_DESC {
            Dimension = D3D12_RESOURCE_DIMENSION.D3D12_RESOURCE_DIMENSION_TEXTURE2D,
            Width = desc.Width,
            Height = desc.Height,
            DepthOrArraySize = checked((ushort)desc.Layers),
            MipLevels = checked((ushort)desc.Mips),
            Format = format,
            SampleDesc = new() { Count = 1 },
            Flags = flags
        };
        return Dx12.CreateCommittedResource(Device, in heap, in resource, D3D12_RESOURCE_STATE_COMMON);
    }

    private static DXGI_FORMAT ViewFormat(Format format) => format switch {
        Format.Rgba8Unorm => DXGI_FORMAT_R8G8B8A8_UNORM,
        Format.Bgra8Unorm => DXGI_FORMAT_B8G8R8A8_UNORM,
        Format.Rgba16Float => DXGI_FORMAT_R16G16B16A16_FLOAT,
        Format.Depth32Float => DXGI_FORMAT_R32_FLOAT,
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    };

    protected override void DestroyTextureCore(ComPtr<ID3D12Resource> texture)
        => texture.Dispose();

    protected override void UploadCore(
        ComPtr<ID3D12Resource> buffer,
        ulong byteOffset,
        scoped ReadOnlySpan<byte> data)
    {
        var commands = BeginCore();
        try {
            UploadCore(commands, buffer, byteOffset, data);
            SubmitCore(commands);
        }
        finally {
            EndCore(commands);
        }
    }

    protected override void UploadCore(ComPtr<ID3D12GraphicsCommandList> commands,
        ComPtr<ID3D12Resource> destination, ulong byteOffset, scoped ReadOnlySpan<byte> data)
    {
        var (upload, offset) = _recording!.Upload(data);
        // Upload heaps stay in GENERIC_READ. A subsequent binding expects COMMON.
        Dx12.Transition(commands, destination, D3D12_RESOURCE_STATE_COMMON, D3D12_RESOURCE_STATE_COPY_DEST);
        Dx12.CopyBuffer(commands, upload, destination, (ulong)data.Length, offset, byteOffset);
        Dx12.Transition(commands, destination, D3D12_RESOURCE_STATE_COPY_DEST, D3D12_RESOURCE_STATE_COMMON);
    }

    protected override ValueTask ReadCoreAsync<T>(
        ComPtr<ID3D12Resource> buffer,
        ulong byteOffset,
        Memory<T> data,
        CancellationToken cancellation)
    {
        Dx12.ReadBuffer(buffer, data.Span, byteOffset);
        return ValueTask.CompletedTask;
    }

    protected override unsafe void CopyCore(
        ComPtr<ID3D12GraphicsCommandList> commands,
        ComPtr<ID3D12Resource> source,
        ComPtr<ID3D12Resource> destination,
        ulong byteCount,
        ulong sourceByteOffset,
        ulong destinationByteOffset,
        BufferUsage destinationUsage)
    {
        // READBACK heaps are permanently in COPY_DEST. Default heaps can be
        // reused by subsequent copies or pipeline bindings in the same list.
        var readback = (destinationUsage & BufferUsage.Readback) != 0;
        using var from = source.Borrow();
        using var to = destination.Borrow();
        Span<D3D12_RESOURCE_BARRIER> transitions = stackalloc D3D12_RESOURCE_BARRIER[readback ? 1 : 2];
        transitions[0] = Dx12.TransitionBarrier(from.Pointer, D3D12_RESOURCE_STATE_COMMON, D3D12_RESOURCE_STATE_COPY_SOURCE);
        if (!readback)
            transitions[1] = Dx12.TransitionBarrier(to.Pointer, D3D12_RESOURCE_STATE_COMMON, D3D12_RESOURCE_STATE_COPY_DEST);
        Dx12.ResourceBarrier(commands, transitions);
        using var list = commands.Borrow();
        list.Pointer->CopyBufferRegion(to.Pointer, destinationByteOffset, from.Pointer, sourceByteOffset, byteCount);
        Dx12.RestoreTransitions(commands, transitions);
    }

    protected override void DispatchCore(ComPtr<ID3D12GraphicsCommandList> commands, Grid groups)
        => Dx12.Dispatch(commands, groups);

    protected override void DispatchIndirectCore(ComPtr<ID3D12GraphicsCommandList> commands,
        ComPtr<ID3D12Resource> groups, ulong byteOffset)
    {
        _dispatchSignature ??= Dx12.CreateDispatchSignature(Device);
        Dx12.Transition(commands, groups, D3D12_RESOURCE_STATE_COMMON, D3D12_RESOURCE_STATE_INDIRECT_ARGUMENT);
        Dx12.DispatchIndirect(commands, _dispatchSignature, groups, byteOffset);
        Dx12.Transition(commands, groups, D3D12_RESOURCE_STATE_INDIRECT_ARGUMENT, D3D12_RESOURCE_STATE_COMMON);
    }

    protected override void DrawCore(ComPtr<ID3D12GraphicsCommandList> commands, DrawRange draw)
    {
        if (_recording!.PortableDraw) Dx12.PushGraphicsConstants(commands, 0, (draw.FirstVertex, draw.FirstInstance));
        Dx12.Draw(commands, draw.VertexCount, draw.InstanceCount, draw.FirstVertex, draw.FirstInstance);
    }

    protected override void DisposeCore()
    {
        while (_inFlight.TryDequeue(out var slot)) slot.Dispose();
        _dispatchSignature?.Dispose();
        _capacity?.Dispose();
        _fence.Dispose();
        _queue.Dispose();
        Device.Dispose();
    }
}
