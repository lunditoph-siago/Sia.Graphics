using System.Runtime.InteropServices;
using Sia.Graphics;
using Sia.Shader.Layout;

namespace Sia.WebGPU;

public sealed partial class WgpuGraphicsDevice
    : GraphicsDevice<WgpuHandle<WGPUBuffer>, WgpuGraphicsCommands, WgpuHandle<WGPUTexture>>
{
    private WgpuHandle<WGPUInstance> _instance;
    private WgpuHandle<WGPUDevice> _device;
    private WgpuHandle<WGPUQueue> _queue;
    private readonly WGPULimits _limits;
    private Task _progress = Task.CompletedTask;

    /// <summary>Borrowed for native pipeline creation. The graphics device owns this reference.</summary>
    public WgpuHandle<WGPUDevice> Device => _device;

    public override Limits Limits { get; }
    public override ShaderLimits ShaderLimits { get; }

    private WgpuGraphicsDevice(WgpuHandle<WGPUInstance> instance, WgpuHandle<WGPUDevice> device)
    {
        var limits = Wgpu.GetLimits(device, out var stages);
        ShaderLimits = GpuTargetProfile.GetShaderLimits(in limits, in stages);
        var groups = limits.MaxComputeWorkgroupsPerDimension;
        Limits = new(limits.MaxBufferSize, limits.MinStorageBufferOffsetAlignment,
            limits.MinUniformBufferOffsetAlignment, groups, groups, groups);
        _limits = limits;
        _instance = instance;
        _device = device;
        _queue = Wgpu.GetQueue(device);
    }

    public static async Task<WgpuGraphicsDevice> CreateAsync(CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        var instance = Wgpu.CreateInstance();
        WgpuHandle<WGPUAdapter> adapter = default;
        WgpuHandle<WGPUDevice> device = default;
        try {
            adapter = await Wgpu.RequestAdapterAsync(instance, cancellation).ConfigureAwait(false);
            device = await Wgpu.RequestDeviceAsync(adapter, cancellation).ConfigureAwait(false);
            return new(instance, device);
        }
        catch {
            Wgpu.Release(ref device);
            Wgpu.Release(ref instance);
            throw;
        }
        finally {
            Wgpu.Release(ref adapter);
        }
    }

    protected override WgpuHandle<WGPUBuffer> CreateBufferCore(in BufferDesc desc)
    {
        var descriptor = WGPUBufferDescriptor.Default;
        descriptor.Size = desc.ByteLength;
        if (desc.Usage.HasFlag(BufferUsage.Storage)) descriptor.Usage |= WGPUBufferUsage.Storage;
        if (desc.Usage.HasFlag(BufferUsage.CopySrc)) descriptor.Usage |= WGPUBufferUsage.CopySrc;
        if (desc.Usage.HasFlag(BufferUsage.CopyDst)) descriptor.Usage |= WGPUBufferUsage.CopyDst;
        if (desc.Usage.HasFlag(BufferUsage.Readback)) descriptor.Usage |= WGPUBufferUsage.MapRead;
        return Wgpu.CreateBuffer(_device, in descriptor);
    }

    protected override void DestroyBufferCore(WgpuHandle<WGPUBuffer> buffer) => Wgpu.Release(ref buffer);

    protected override WgpuHandle<WGPUTexture> CreateTextureCore(in TextureDesc desc)
    {
        if (desc.Width > _limits.MaxTextureDimension2D || desc.Height > _limits.MaxTextureDimension2D
            || desc.Layers > _limits.MaxTextureArrayLayers)
            throw new ArgumentOutOfRangeException(nameof(desc));
        var descriptor = WGPUTextureDescriptor.Default;
        descriptor.Dimension = WGPUTextureDimension._2D;
        descriptor.Size = new() { Width = desc.Width, Height = desc.Height, DepthOrArrayLayers = desc.Layers };
        descriptor.MipLevelCount = desc.Mips;
        descriptor.Format = ToNative(desc.Format);
        if (desc.Usage.HasFlag(TextureUsage.Sampled)) descriptor.Usage |= WGPUTextureUsage.TextureBinding;
        if (desc.Usage.HasFlag(TextureUsage.Attachment)) descriptor.Usage |= WGPUTextureUsage.RenderAttachment;
        if (desc.Usage.HasFlag(TextureUsage.CopySrc)) descriptor.Usage |= WGPUTextureUsage.CopySrc;
        if (desc.Usage.HasFlag(TextureUsage.CopyDst)) descriptor.Usage |= WGPUTextureUsage.CopyDst;
        return Wgpu.CreateTexture(_device, in descriptor);
    }

    private static WGPUTextureFormat ToNative(Format format) => format switch {
        Format.Rgba8Unorm => WGPUTextureFormat.RGBA8Unorm,
        Format.Bgra8Unorm => WGPUTextureFormat.BGRA8Unorm,
        Format.Rgba16Float => WGPUTextureFormat.RGBA16Float,
        Format.Depth32Float => WGPUTextureFormat.Depth32Float,
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    };

    protected override void DestroyTextureCore(WgpuHandle<WGPUTexture> texture) => Wgpu.Release(ref texture);

    protected override void UploadCore(WgpuHandle<WGPUBuffer> buffer, ulong byteOffset, scoped ReadOnlySpan<byte> data)
        => Wgpu.WriteBuffer(_queue, buffer, data, byteOffset);

    protected override async ValueTask ReadCoreAsync<T>(WgpuHandle<WGPUBuffer> buffer,
        ulong byteOffset, Memory<T> data, CancellationToken cancellation)
    {
        // WebGPU maps start on eight-byte boundaries. A portable slice can start four bytes later.
        var start = byteOffset & ~7UL;
        var prefix = (int)(byteOffset - start);
        var length = (ulong)MemoryMarshal.AsBytes(data.Span).Length + (ulong)prefix;
        await _progress.WaitAsync(cancellation).ConfigureAwait(false);
        await PumpAsync(Wgpu.MapBufferReadAsync(buffer, start, length, cancellation)).ConfigureAwait(false);
        try {
            cancellation.ThrowIfCancellationRequested();
            var words = Wgpu.GetMappedRangeReadOnly<uint>(buffer, start, checked((int)(length / sizeof(uint))));
            MemoryMarshal.AsBytes(words[(prefix / sizeof(uint))..]).CopyTo(MemoryMarshal.AsBytes(data.Span));
        }
        finally {
            Wgpu.UnmapBuffer(buffer);
        }
    }

    protected override WgpuGraphicsCommands BeginCore() => new(this);

    protected override void PrepareCore(WgpuGraphicsCommands commands) => commands.Binding = true;

    protected override void CopyCore(WgpuGraphicsCommands commands, WgpuHandle<WGPUBuffer> source,
        WgpuHandle<WGPUBuffer> destination, ulong byteCount, ulong sourceByteOffset,
        ulong destinationByteOffset, BufferUsage destinationUsage)
        => Wgpu.CopyBuffer(commands.Encoder, source, destination, byteCount, sourceByteOffset, destinationByteOffset);

    protected override void DispatchCore(WgpuGraphicsCommands commands, Grid groups)
        => Wgpu.DispatchWorkgroups(commands.ComputePass, groups);

    protected override void DrawCore(WgpuGraphicsCommands commands, DrawRange draw)
        => Wgpu.Draw(commands.RenderPass, draw.VertexCount, draw.InstanceCount, draw.FirstVertex, draw.FirstInstance);

    protected override void FinishPassCore(WgpuGraphicsCommands commands) => commands.EndPass();

    protected override void SubmitCore(WgpuGraphicsCommands commands)
    {
        var buffer = Wgpu.FinishCommandEncoder(commands.Encoder);
        try {
            Wgpu.Submit(_queue, buffer);
        }
        finally {
            Wgpu.Release(ref buffer);
        }
    }

    protected override void EndCore(WgpuGraphicsCommands commands) => commands.Close();

    protected override Task CompletionCore()
        => _progress = ProgressAsync(_progress, Wgpu.OnSubmittedWorkDoneAsync(_queue));

    private async Task ProgressAsync(Task previous, Task completion)
    {
        // Keep one event pump per instance and drain each native callback even if an earlier ticket failed.
        try {
            await previous.ConfigureAwait(false);
        }
        finally {
            await PumpAsync(completion).ConfigureAwait(false);
        }
    }

    private async Task PumpAsync(Task completion)
    {
        if (!OperatingSystem.IsBrowser()) {
            while (!completion.IsCompleted) {
                Wgpu.ProcessEvents(_instance);
                if (!completion.IsCompleted)
                    await Task.WhenAny(completion, Task.Delay(1)).ConfigureAwait(false);
            }
        }
        await completion.ConfigureAwait(false);
    }

    protected override void DisposeCore()
    {
        Wgpu.Release(ref _queue);
        Wgpu.Release(ref _device);
        Wgpu.Release(ref _instance);
    }
}
