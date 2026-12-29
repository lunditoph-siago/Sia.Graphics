#if BROWSER
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;
using System.Text;
using Sia.Graphics;

namespace Sia.WebGPU;

public sealed partial class WgpuGraphicsDevice
{
    /// <summary>Present from a managed Worker through a 2D canvas when direct transfer is unavailable.</summary>
    public ValueTask<ISurface> CreateReadbackSurfaceAsync(SurfaceSource.Canvas source, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellation.ThrowIfCancellationRequested();
        CheckIdle();
        if (IsLost) throw new DeviceLostException("The WebGPU device was lost.");
        return CreateCanvasAsync(source.Selector, readback: true, cancellation);
    }

    private async ValueTask<ISurface> CreateCanvasAsync(string selector, bool readback, CancellationToken cancellation)
    {
        if (!IsCanvasSelector(selector))
            throw new ArgumentException("Expected an ASCII canvas ID selector such as #canvas.", nameof(selector));

        var thread = InitializeCanvasWorker();
        if (thread == 0 && readback)
            throw new InvalidOperationException("Canvas readback requires a managed render Worker.");
        var canvas = new CanvasBinding(selector, thread);
        try {
            canvas.Attach(_device.Handle, readback);
            var started = Stopwatch.GetTimestamp();
            while (thread != 0 && !canvas.IsReady) {
                cancellation.ThrowIfCancellationRequested();
                canvas.CheckError();
                if (Stopwatch.GetElapsedTime(started) >= TimeSpan.FromSeconds(5))
                    throw new TimeoutException("Canvas binding timed out.");
                await NextBrowserTurn();
                await Task.Yield();
            }
            cancellation.ThrowIfCancellationRequested();
            CheckIdle();
            if (IsLost) throw new DeviceLostException("The WebGPU device was lost.");
            if (readback) return AttachSurface(new ReadbackSurface(this, canvas));
            var surface = WrapSurface(Wgpu.CreateCanvasSurface(_instance, selector));
            surface.Canvas = canvas;
            return surface;
        }
        catch {
            canvas.Dispose();
            throw;
        }
    }

    private static bool IsCanvasSelector(string? selector)
    {
        if (selector is not ['#', var first, ..] || !char.IsAsciiLetter(first)) return false;
        foreach (var c in selector.AsSpan(2)) {
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')) return false;
        }
        return true;
    }

    private sealed unsafe class CanvasBinding(string selector, nuint thread) : IDisposable
    {
        private readonly byte[] _selector = Encoding.UTF8.GetBytes(selector + "\0");
        private int _token;

        public void Attach(nint device, bool readback)
        {
            fixed (byte* id = _selector) {
                if (thread == 0 && NativeFindCanvas(id) == 0)
                    throw new SurfaceLostException("The selected HTML canvas was not found on the main thread.");
                _token = NativeObserveDevice(id, device);
                if (_token == 0) throw new InvalidOperationException("This canvas already has a surface.");
                if (thread != 0 && NativeBindCanvas(id, thread, readback ? 1 : 0, _token) != 0)
                    throw new OutOfMemoryException("Could not allocate the canvas binding request.");
            }
        }

        public bool IsReady {
            get {
                fixed (byte* id = _selector) {
                    return NativeCanvasReady(id) switch {
                        < 0 => throw new SurfaceLostException("The page closed before the canvas could be bound."),
                        0 => false,
                        _ => true
                    };
                }
            }
        }

        public void CheckError()
        {
            nint error;
            fixed (byte* id = _selector) error = NativeTakeCanvasError(id);
            if (error == 0) return;
            try { throw new WgpuException(Marshal.PtrToStringUTF8(error) ?? "Canvas GPU error."); }
            finally { NativeFree(error); }
        }

        public bool PixelsPending(bool includePresentation)
        {
            fixed (byte* id = _selector) return NativePixelsPending(id, includePresentation ? 1 : 0) != 0;
        }

        public void ReadPixels(nint buffer, PixelSize size, uint stride)
        {
            fixed (byte* id = _selector) NativeReadPixels(id, buffer, (int)size.Width, (int)size.Height, (int)stride);
        }

        public void Dispose()
        {
            if (_token == 0) return;
            fixed (byte* id = _selector) {
                try {
                    if (thread != 0 && NativeDetachCanvas(id, thread, _token) != 0)
                        throw new OutOfMemoryException("Could not allocate the canvas release request.");
                }
                finally {
                    NativeReleaseCanvas(id, _token);
                    _token = 0;
                }
            }
        }
    }

    // Only the explicit Worker readback path allocates a staging buffer or copies pixels.
    private sealed class ReadbackSurface(WgpuGraphicsDevice device, CanvasBinding canvas) : Surface(device)
    {
        protected override SurfaceCapabilities QueryCapabilitiesCore()
        {
            var max = ((WgpuGraphicsDevice)Device)._limits.MaxTextureDimension2D;
            return new(new[] { Format.Rgba8Unorm }, new[] { PresentMode.Fifo }, TextureUsage.Attachment,
                new(1, 1), new(max, max));
        }

        protected override SwapChainBase CreateSwapChainCore(Format format, PresentMode mode, TextureUsage usage)
            => new ReadbackSwapChain(this, canvas, format, mode, usage);

        protected override void DisposeCore() => canvas.Dispose();
    }

    private sealed class ReadbackSwapChain(ReadbackSurface surface, CanvasBinding canvas,
        Format format, PresentMode mode, TextureUsage usage) : SwapChainBase(surface, format, mode, usage)
    {
        private WgpuHandle<WGPUTexture> _texture;
        private WgpuHandle<WGPUBuffer> _buffer;
        private PixelSize _size;
        private uint _stride;

        protected override FrameStatus AcquireCore(PixelSize size, out WgpuHandle<WGPUTexture> texture, out PixelSize actual)
        {
            canvas.CheckError();
            var graphics = (WgpuGraphicsDevice)Device;
            var max = graphics._limits.MaxTextureDimension2D;
            actual = new(System.Math.Min(size.Width, max), System.Math.Min(size.Height, max));
            texture = default;
            if (canvas.PixelsPending(includePresentation: true)) return FrameStatus.Skipped;
            if (_size != actual) Resize(graphics, actual);
            texture = _texture;
            return FrameStatus.Success;
        }

        private void Resize(WgpuGraphicsDevice graphics, PixelSize size)
        {
            var stride = checked((size.Width * 4 + 255) & ~255u);
            var bytes = (ulong)stride * size.Height;
            if (bytes > graphics._limits.MaxBufferSize || bytes > int.MaxValue)
                throw new InvalidOperationException("Canvas exceeds the GPU readback buffer limit.");

            var texture = graphics.CreateTextureCore(new(size.Width, size.Height, 1, 1, Format,
                TextureUsage.Attachment | TextureUsage.CopySrc));
            WgpuHandle<WGPUBuffer> buffer;
            try {
                buffer = graphics.CreateBufferCore(new(bytes, BufferUsage.CopyDst | BufferUsage.Readback));
            }
            catch {
                Wgpu.Release(ref texture);
                throw;
            }
            ReleaseResources();
            _texture = texture;
            _buffer = buffer;
            _size = size;
            _stride = stride;
        }

        protected override FrameStatus PresentCore()
        {
            var graphics = (WgpuGraphicsDevice)Device;
            var encoder = Wgpu.CreateCommandEncoder(graphics._device);
            WgpuHandle<WGPUCommandBuffer> commands = default;
            try {
                Wgpu.CopyTextureToBuffer(encoder, _texture, _buffer, _size.Width, _size.Height, _stride);
                commands = Wgpu.FinishCommandEncoder(encoder);
                Wgpu.Submit(graphics._queue, commands);
            }
            finally {
                Wgpu.Release(ref commands);
                Wgpu.Release(ref encoder);
            }
            canvas.ReadPixels(_buffer.Handle, _size, _stride);
            return FrameStatus.Success;
        }

        protected override void ReleaseCore(FrameDisposition disposition) { }

        private void ReleaseResources()
        {
            Wgpu.Release(ref _buffer);
            Wgpu.Release(ref _texture);
        }

        protected override async ValueTask DisposeCoreAsync()
        {
            try {
                // The host may have stopped pumping messages. Only mapping borrows the GPU buffer.
                while (canvas.PixelsPending(includePresentation: false) && !Device.IsLost) await NextBrowserTurn();
            }
            finally {
                ReleaseResources();
            }
        }
    }

    [DllImport("__Internal_emscripten", EntryPoint = "siaGraphicsCanvasThread")]
    private static extern nuint InitializeCanvasWorker();

    [JSImport("globalThis.__siaGraphicsNextTurn")]
    [return: JSMarshalAs<JSType.Promise<JSType.Void>>]
    private static partial Task NextBrowserTurn();

    [DllImport("__Internal_emscripten", EntryPoint = "siaGraphicsFindCanvas")]
    private static extern unsafe int NativeFindCanvas(byte* selector);
    [DllImport("__Internal_emscripten", EntryPoint = "siaGraphicsObserveDevice")]
    private static extern unsafe int NativeObserveDevice(byte* selector, nint device);
    [DllImport("__Internal_emscripten", EntryPoint = "siaGraphicsBindCanvas")]
    private static extern unsafe int NativeBindCanvas(byte* selector, nuint thread, int readback, int token);
    [DllImport("__Internal_emscripten", EntryPoint = "siaGraphicsDetachCanvas")]
    private static extern unsafe int NativeDetachCanvas(byte* selector, nuint thread, int token);
    [DllImport("__Internal_emscripten", EntryPoint = "siaGraphicsCanvasReady")]
    private static extern unsafe int NativeCanvasReady(byte* selector);
    [DllImport("__Internal_emscripten", EntryPoint = "siaGraphicsTakeCanvasError")]
    private static extern unsafe nint NativeTakeCanvasError(byte* selector);
    [DllImport("__Internal_emscripten", EntryPoint = "siaGraphicsFree")]
    private static extern void NativeFree(nint pointer);
    [DllImport("__Internal_emscripten", EntryPoint = "siaGraphicsReadPixels")]
    private static extern unsafe void NativeReadPixels(byte* selector, nint buffer, int width, int height, int stride);
    [DllImport("__Internal_emscripten", EntryPoint = "siaGraphicsPixelsPending")]
    private static extern unsafe int NativePixelsPending(byte* selector, int includePresentation);
    [DllImport("__Internal_emscripten", EntryPoint = "siaGraphicsReleaseCanvas")]
    private static extern unsafe void NativeReleaseCanvas(byte* selector, int token);
}
#endif
