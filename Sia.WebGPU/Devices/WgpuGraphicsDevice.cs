using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Sia.Graphics;
using Sia.Shader.Layout;

namespace Sia.WebGPU;

public sealed partial class WgpuGraphicsDevice
    : GraphicsDevice<WgpuHandle<WGPUBuffer>, WgpuGraphicsCommands, WgpuHandle<WGPUTexture>>
{
    private WgpuHandle<WGPUInstance> _instance;
    private WgpuHandle<WGPUAdapter> _adapter;
    private WgpuHandle<WGPUDevice> _device;
    private WgpuHandle<WGPUQueue> _queue;
    private readonly WGPULimits _limits;
    private readonly Task _lost;

    /// <summary>Borrowed for native pipeline creation. The graphics device owns this reference.</summary>
    public WgpuHandle<WGPUDevice> Device => _device;

    public override Limits Limits { get; }
    public override ShaderLimits ShaderLimits { get; }
    public override bool IsLost => _lost.IsCompleted;

    private WgpuGraphicsDevice(WgpuHandle<WGPUInstance> instance, WgpuHandle<WGPUAdapter> adapter,
        WgpuHandle<WGPUDevice> device, Task lost)
    {
        var limits = Wgpu.GetLimits(device, out var stages);
        ShaderLimits = GpuTargetProfile.GetShaderLimits(in limits, in stages);
        var groups = limits.MaxComputeWorkgroupsPerDimension;
        Limits = new(limits.MaxBufferSize, limits.MinStorageBufferOffsetAlignment,
            limits.MinUniformBufferOffsetAlignment, groups, groups, groups);
        _limits = limits;
        _instance = instance;
        _adapter = adapter;
        _device = device;
        _lost = lost;
        _queue = Wgpu.GetQueue(device);
    }

    public static async Task<WgpuGraphicsDevice> CreateAsync(CancellationToken cancellation = default)
        => (await CreateCoreAsync(null, cancellation).ConfigureAwait(OperatingSystem.IsBrowser())).Device;

    private static async Task<(WgpuGraphicsDevice Device, ISurface? Surface)> CreateCoreAsync(
        SurfaceSource? source, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var instance = Wgpu.CreateInstance();
        WgpuHandle<WGPUAdapter> adapter = default;
        WgpuHandle<WGPUDevice> device = default;
        WgpuHandle<WGPUSurface> surface = default;
        WgpuGraphicsDevice? graphics = null;
        try {
            // Native adapters must be selected for the actual window. A browser binds its canvas
            // on the render thread after the device exists.
            if (source != null && !OperatingSystem.IsBrowser())
                surface = CreateNativeSurface(instance, source);
            adapter = await Wgpu.RequestDefaultAdapterAsync(instance, surface, cancellation)
                .ConfigureAwait(OperatingSystem.IsBrowser());
            device = await RequestDeviceAsync(adapter, cancellation, out var lost).ConfigureAwait(OperatingSystem.IsBrowser());
            cancellation.ThrowIfCancellationRequested();
            graphics = new(instance, adapter, device, lost);
            if (source == null) return (graphics, null);
            var output = surface.IsNull
                ? await graphics.CreateSurfaceAsync(source, cancellation)
                : graphics.WrapSurface(Wgpu.Move(ref surface));
            return (graphics, output);
        }
        catch {
            Wgpu.Release(ref surface);
            if (graphics != null) await graphics.DisposeAsync();
            else {
                Wgpu.Release(ref device);
                Wgpu.Release(ref adapter);
                Wgpu.Release(ref instance);
            }
            throw;
        }
    }

    private static unsafe Task<WgpuHandle<WGPUDevice>> RequestDeviceAsync(
        WgpuHandle<WGPUAdapter> adapter, CancellationToken cancellation, out Task lost)
    {
        var descriptor = WGPUDeviceDescriptor.Default;
        // The one-shot native callback owns its state even if the caller cancels the device request.
        var state = Wgpu.AsyncRequestState<bool>.Create();
        lost = state.Task;
        descriptor.DeviceLostCallbackInfo = new() {
            Mode = WGPUCallbackMode.AllowSpontaneous,
            Callback = (delegate* unmanaged[Cdecl]<WGPUDevice**, WGPUDeviceLostReason, WGPUStringView, void*, void*, void>)
                (delegate* unmanaged[Cdecl]<WGPUDevice**, WGPUDeviceLostReason, WgpuCallbackMessage, void*, void*, void>)&OnDeviceLost,
            Userdata1 = state.UserData,
        };
        try {
            return Wgpu.RequestDeviceAsync(adapter, descriptor, cancellation);
        }
        catch {
            state.Dispose();
            throw;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe void OnDeviceLost(WGPUDevice** device, WGPUDeviceLostReason reason,
        WgpuCallbackMessage message, void* userdata1, void* userdata2)
    {
        using var state = Wgpu.AsyncRequestState<bool>.FromUserData(userdata1);
        state.TrySetResult(true);
    }

    protected override WgpuHandle<WGPUBuffer> CreateBufferCore(in BufferDesc desc)
    {
        var descriptor = WGPUBufferDescriptor.Default;
        descriptor.Size = desc.ByteLength;
        // A storage read may need a private snapshot when another slice is writable.
        if (desc.Usage.HasFlag(BufferUsage.Storage)) descriptor.Usage |= WGPUBufferUsage.Storage | WGPUBufferUsage.CopySrc;
        if (desc.Usage.HasFlag(BufferUsage.CopySrc)) descriptor.Usage |= WGPUBufferUsage.CopySrc;
        if (desc.Usage.HasFlag(BufferUsage.CopyDst)) descriptor.Usage |= WGPUBufferUsage.CopyDst;
        if (desc.Usage.HasFlag(BufferUsage.Readback)) descriptor.Usage |= WGPUBufferUsage.MapRead;
        if (desc.Usage.HasFlag(BufferUsage.Indirect)) descriptor.Usage |= WGPUBufferUsage.Indirect;
        return Wgpu.CreateBuffer(_device, in descriptor);
    }

    protected override void DestroyBufferCore(WgpuHandle<WGPUBuffer> buffer)
    {
        // The owner has retired after its last submission. A cached group may still reference it.
        Wgpu.DestroyBuffer(buffer);
        Wgpu.Release(ref buffer);
    }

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
        descriptor.Usage = ToNative(desc.Usage);
        return Wgpu.CreateTexture(_device, in descriptor);
    }

    private static WGPUTextureUsage ToNative(TextureUsage usage)
    {
        var result = WGPUTextureUsage.None;
        if (usage.HasFlag(TextureUsage.Sampled)) result |= WGPUTextureUsage.TextureBinding;
        if (usage.HasFlag(TextureUsage.Attachment)) result |= WGPUTextureUsage.RenderAttachment;
        if (usage.HasFlag(TextureUsage.CopySrc)) result |= WGPUTextureUsage.CopySrc;
        if (usage.HasFlag(TextureUsage.CopyDst)) result |= WGPUTextureUsage.CopyDst;
        return result;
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
        await WaitCoreAsync(Wgpu.MapBufferReadAsync(buffer, start, length, cancellation), default)
            .ConfigureAwait(OperatingSystem.IsBrowser());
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

    protected override void UploadCore(WgpuGraphicsCommands commands, WgpuHandle<WGPUBuffer> destination,
        ulong byteOffset, scoped ReadOnlySpan<byte> data)
    {
        // WriteBuffer runs before the batch. Record the destination copy at its exact position.
        if (data.Length < k_StagingSize) {
            uint offset;
            while (!TryStage(_staging[_copyPage], data, 4, out offset)) {
                if (_copyPage + 1 == _staging.Count) _staging.Add(new());
                _copyPage++;
            }
            Wgpu.CopyBuffer(commands.Encoder, _staging[_copyPage].Buffer, destination, (ulong)data.Length, offset, byteOffset);
            return;
        }
        var upload = CreateMappedBuffer(data, WGPUBufferUsage.CopySrc);
        try {
            Wgpu.CopyBuffer(commands.Encoder, upload, destination, (ulong)data.Length, destinationByteOffset: byteOffset);
        }
        finally {
            Wgpu.Release(ref upload);
        }
    }

    protected override void CopyCore(WgpuGraphicsCommands commands, WgpuHandle<WGPUBuffer> source,
        WgpuHandle<WGPUBuffer> destination, ulong byteCount, ulong sourceByteOffset,
        ulong destinationByteOffset, BufferUsage destinationUsage)
        => Wgpu.CopyBuffer(commands.Encoder, source, destination, byteCount, sourceByteOffset, destinationByteOffset);

    protected override void DispatchCore(WgpuGraphicsCommands commands, Grid groups)
        => Wgpu.DispatchWorkgroups(commands.ComputePass, groups);

    protected override void DispatchIndirectCore(WgpuGraphicsCommands commands, WgpuHandle<WGPUBuffer> groups, ulong byteOffset)
        => Wgpu.DispatchWorkgroupsIndirect(commands.ComputePass, groups, byteOffset);

    protected override void DrawCore(WgpuGraphicsCommands commands, DrawRange draw)
        => Wgpu.Draw(commands.RenderPass, draw.VertexCount, draw.InstanceCount, draw.FirstVertex, draw.FirstInstance);

    protected override IDisposable? RenderEmptyCore(WgpuGraphicsCommands commands, in RenderTarget target)
    {
        commands.BeginRenderPass(target);
        return null;
    }

    protected override void FinishPassCore(WgpuGraphicsCommands commands) => commands.EndPass();

    protected override void SubmitCore(WgpuGraphicsCommands commands)
    {
        var buffer = Wgpu.FinishCommandEncoder(commands.Encoder);
        try {
            // Queue order protects earlier submissions using these same pages.
            for (var i = 0; i <= _copyPage; i++) {
                var page = _staging[i];
                if (page.Size != 0) Wgpu.WriteBuffer<byte>(_queue, page.Buffer, page.Data.AsSpan(0, page.Size));
            }
            Wgpu.Submit(_queue, buffer);
        }
        finally {
            Wgpu.Release(ref buffer);
        }
    }

    protected override void EndCore(WgpuGraphicsCommands commands)
    {
        for (var i = 0; i <= _copyPage; i++) _staging[i].Size = 0;
        _copyPage = 0;
        commands.Close();
    }

    protected override Task CompletionCore()
    {
        var completion = Wgpu.OnSubmittedWorkDoneAsync(_queue);
        PollCore();
        return completion;
    }

    // Keep Dawn event processing on the serialized device stream. A background pump
    // can race swap-chain presentation or reconfiguration on the window thread.
    protected override void PollCore()
    {
        if (!OperatingSystem.IsBrowser()) Wgpu.ProcessEvents(_instance);
    }

    protected override async Task WaitCoreAsync(Task completion, CancellationToken cancellation)
    {
        if (!OperatingSystem.IsBrowser()) {
            while (!completion.IsCompleted) {
                cancellation.ThrowIfCancellationRequested();
                PollCore();
                if (!completion.IsCompleted)
                    await Task.WhenAny(completion, Task.Delay(1, cancellation)).ConfigureAwait(false);
            }
        }
        await completion.WaitAsync(cancellation).ConfigureAwait(OperatingSystem.IsBrowser());
    }

    protected override void DisposeCore()
    {
        foreach (var page in _staging) Wgpu.Release(ref page.Buffer);
        Wgpu.Release(ref _queue);
        Wgpu.Release(ref _device);
        Wgpu.Release(ref _adapter);
        Wgpu.Release(ref _instance);
    }
}
