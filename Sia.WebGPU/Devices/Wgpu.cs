#if BROWSER
global using unsafe WgpuCallbackMessage = Sia.WebGPU.Native.WGPUStringView*;
#else
global using WgpuCallbackMessage = Sia.WebGPU.Native.WGPUStringView;
#endif

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using WgpuCanvasSurfaceSource = Sia.WebGPU.WGPUEmscriptenSurfaceSourceCanvasHTMLSelector;

namespace Sia.WebGPU;

public static unsafe partial class Wgpu
{
    private static T* GetPointer<T>(WgpuHandle<T> handle)
        where T : unmanaged
    {
        return handle.IsNull
            ? throw new ArgumentException(
                $"The {typeof(T).Name} handle is null.", nameof(handle))
            : handle.Pointer;
    }

    public static WgpuHandle<WGPUInstance> CreateInstance()
    {
        var descriptor = new WGPUInstanceDescriptor {
            NextInChain = null,
            RequiredFeatureCount = 0,
            RequiredFeatures = null,
            RequiredLimits = null,
        };

        return CreateInstance(in descriptor);
    }

    public static WgpuHandle<WGPUInstance> CreateSpirvInstance()
    {
#if BROWSER
        return CreateInstance();
#else
        var feature = WGPUInstanceFeatureName.ShaderSourceSPIRV;
        var descriptor = new WGPUInstanceDescriptor {
            NextInChain = null,
            RequiredFeatureCount = 1,
            RequiredFeatures = &feature,
            RequiredLimits = null,
        };
        return CreateInstance(in descriptor);
#endif
    }

    public static WgpuHandle<WGPUInstance> CreateInstance(in WGPUInstanceDescriptor descriptor)
    {
        fixed (WGPUInstanceDescriptor* descriptorPtr = &descriptor) {
            return WgpuHandle<WGPUInstance>.FromPointer(
                WgpuUnsafe.wgpuCreateInstance(descriptorPtr));
        }
    }

    public static void ProcessEvents(WgpuHandle<WGPUInstance> instance) =>
        WgpuUnsafe.wgpuInstanceProcessEvents(GetPointer(instance));

    public static WgpuHandle<WGPUSurface> CreateSurface(
        WgpuHandle<WGPUInstance> instance,
        in WGPUSurfaceDescriptor descriptor)
    {
        fixed (WGPUSurfaceDescriptor* descriptorPtr = &descriptor) {
            return WgpuHandle<WGPUSurface>.FromPointer(
                WgpuUnsafe.wgpuInstanceCreateSurface(GetPointer(instance), descriptorPtr));
        }
    }

    public static WgpuHandle<WGPUSurface> CreateWindowsSurface(
        WgpuHandle<WGPUInstance> instance,
        nint hinstance,
        nint hwnd,
        string? label = null)
    {
        if (hinstance == 0) {
            throw new ArgumentException("HINSTANCE must not be zero.", nameof(hinstance));
        }
        if (hwnd == 0) {
            throw new ArgumentException("HWND must not be zero.", nameof(hwnd));
        }

        using var labelString = WgpuOwnedString.Create(label);
        var source = new WGPUSurfaceSourceWindowsHWND {
            Chain = new WGPUChainedStruct {
                Next = null,
                SType = WGPUSType.SurfaceSourceWindowsHWND,
            },
            Hinstance = (void*)hinstance,
            Hwnd = (void*)hwnd,
        };

        var descriptor = new WGPUSurfaceDescriptor {
            NextInChain = &source.Chain,
            Label = labelString.View,
        };

        return CreateSurface(instance, in descriptor);
    }

    public static WgpuHandle<WGPUSurface> CreateMetalLayerSurface(
        WgpuHandle<WGPUInstance> instance,
        nint layer,
        string? label = null)
    {
        if (layer == 0) {
            throw new ArgumentException("CAMetalLayer must not be zero.", nameof(layer));
        }

        using var labelString = WgpuOwnedString.Create(label);
        var source = new WGPUSurfaceSourceMetalLayer {
            Chain = new WGPUChainedStruct {
                Next = null,
                SType = WGPUSType.SurfaceSourceMetalLayer,
            },
            Layer = (void*)layer,
        };
        var descriptor = new WGPUSurfaceDescriptor {
            NextInChain = &source.Chain,
            Label = labelString.View,
        };

        return CreateSurface(instance, in descriptor);
    }

    public static WgpuHandle<WGPUSurface> CreateWaylandSurface(
        WgpuHandle<WGPUInstance> instance,
        nint display,
        nint surface,
        string? label = null)
    {
        if (display == 0) {
            throw new ArgumentException("Wayland display must not be zero.", nameof(display));
        }
        if (surface == 0) {
            throw new ArgumentException("Wayland surface must not be zero.", nameof(surface));
        }

        using var labelString = WgpuOwnedString.Create(label);
        var source = new WGPUSurfaceSourceWaylandSurface {
            Chain = new WGPUChainedStruct {
                Next = null,
                SType = WGPUSType.SurfaceSourceWaylandSurface,
            },
            Display = (void*)display,
            Surface = (void*)surface,
        };
        var descriptor = new WGPUSurfaceDescriptor {
            NextInChain = &source.Chain,
            Label = labelString.View,
        };

        return CreateSurface(instance, in descriptor);
    }

    public static WgpuHandle<WGPUSurface> CreateXlibSurface(
        WgpuHandle<WGPUInstance> instance,
        nint display,
        ulong window,
        string? label = null)
    {
        if (display == 0) {
            throw new ArgumentException("Xlib display must not be zero.", nameof(display));
        }
        if (window == 0) {
            throw new ArgumentException("Xlib window must not be zero.", nameof(window));
        }

        using var labelString = WgpuOwnedString.Create(label);
        var source = new WGPUSurfaceSourceXlibWindow {
            Chain = new WGPUChainedStruct {
                Next = null,
                SType = WGPUSType.SurfaceSourceXlibWindow,
            },
            Display = (void*)display,
            Window = window,
        };
        var descriptor = new WGPUSurfaceDescriptor {
            NextInChain = &source.Chain,
            Label = labelString.View,
        };

        return CreateSurface(instance, in descriptor);
    }

    public static WgpuHandle<WGPUSurface> CreateXcbSurface(
        WgpuHandle<WGPUInstance> instance,
        nint connection,
        uint window,
        string? label = null)
    {
        if (connection == 0) {
            throw new ArgumentException("XCB connection must not be zero.", nameof(connection));
        }
        if (window == 0) {
            throw new ArgumentException("XCB window must not be zero.", nameof(window));
        }

        using var labelString = WgpuOwnedString.Create(label);
        var source = new WGPUSurfaceSourceXCBWindow {
            Chain = new WGPUChainedStruct {
                Next = null,
                SType = WGPUSType.SurfaceSourceXCBWindow,
            },
            Connection = (void*)connection,
            Window = window,
        };
        var descriptor = new WGPUSurfaceDescriptor {
            NextInChain = &source.Chain,
            Label = labelString.View,
        };

        return CreateSurface(instance, in descriptor);
    }

    public static WgpuHandle<WGPUSurface> CreateCanvasSurface(
        WgpuHandle<WGPUInstance> instance,
        string selector,
        string? label = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(selector);
        if (selector.Contains('\0')) throw new ArgumentException("Canvas selector must not contain NUL.", nameof(selector));

        using var selectorString = WgpuOwnedString.Create(selector);
        using var labelString = WgpuOwnedString.Create(label);
        var source = WgpuCanvasSurfaceSource.Default;
        source.Selector = selectorString.View;
        var descriptor = new WGPUSurfaceDescriptor {
            NextInChain = &source.Chain,
            Label = labelString.View,
        };

        return CreateSurface(instance, in descriptor);
    }

    private static T[] CopyNativeArray<T>(T* pointer, nuint count)
        where T : unmanaged
    {
        var length = checked((int)count);
        if (pointer == null && length != 0) {
            throw new WgpuException("WebGPU returned a null array with a nonzero length.");
        }
        return new ReadOnlySpan<T>(pointer, length).ToArray();
    }

    internal static WgpuException CreateRequestException(string operation, string status, WGPUStringView message)
        => CreateRequestException(operation, status, WgpuStringViewText.ToString(message));

    private static WgpuException CreateRequestException(string operation, string status, string? details)
        => string.IsNullOrWhiteSpace(details)
            ? new WgpuException($"{operation} failed with status {status}.")
            : new WgpuException($"{operation} failed with status {status}: {details}");

    internal sealed class AsyncRequestState<T> : IDisposable
    {
        private GCHandle _selfHandle;

        private AsyncRequestState(TaskCompletionSource<T> completion)
        {
            Completion = completion;
        }

        public TaskCompletionSource<T> Completion { get; }

        public Task<T> Task => Completion.Task;

        public void* UserData => (void*)GCHandle.ToIntPtr(_selfHandle);

        public static AsyncRequestState<T> Create()
        {
            var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            var state = new AsyncRequestState<T>(completion);
            state._selfHandle = GCHandle.Alloc(state);
            return state;
        }

        public static AsyncRequestState<T> FromUserData(void* userdata)
        {
            var handle = GCHandle.FromIntPtr((nint)userdata);
            return (AsyncRequestState<T>)handle.Target!;
        }

        public bool TrySetResult(T value) => Completion.TrySetResult(value);

        public void TrySetException(Exception exception) => Completion.TrySetException(exception);

        public void Dispose()
        {
            if (_selfHandle.IsAllocated) {
                _selfHandle.Free();
            }
        }
    }

    internal static WGPUStringView ReadCallbackMessage(WgpuCallbackMessage message) =>
#if BROWSER
        message == null ? default : *message;
#else
        message;
#endif
}

public static partial class Wgpu
{
    private static async Task AwaitBufferMapAsync(
        Task<bool> nativeTask,
        WgpuHandle<WGPUBuffer> buffer,
        CancellationToken cancellationToken)
    {
        try {
            // Emdawn keeps the JS buffer table on the Worker that started the map.
            await nativeTask.ConfigureAwait(OperatingSystem.IsBrowser());
            if (cancellationToken.IsCancellationRequested) {
                UnmapBuffer(buffer);
                cancellationToken.ThrowIfCancellationRequested();
            }
        }
        finally {
            Release(ref buffer);
        }
    }

    private static Task<T> AwaitRequestAsync<T>(Task<T> nativeTask, CancellationToken cancellationToken, Action<T> release)
        => cancellationToken.CanBeCanceled ? WaitAsync(nativeTask, cancellationToken, release) : nativeTask;

    private static async Task<T> WaitAsync<T>(Task<T> nativeTask, CancellationToken cancellationToken, Action<T> release)
    {
        try {
            return await nativeTask.WaitAsync(cancellationToken).ConfigureAwait(OperatingSystem.IsBrowser());
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            // Cancellation stops the wait, but the callback can still return an owned handle.
            _ = ReleaseWhenCompletedAsync(nativeTask, release);
            throw;
        }

        static async Task ReleaseWhenCompletedAsync(Task<T> task, Action<T> release)
        {
            T result;
            try {
                result = await task.ConfigureAwait(OperatingSystem.IsBrowser());
            }
            catch {
                return;
            }
            release(result);
        }
    }
}

public sealed class WgpuException : Exception
{
    public WgpuException(string message)
        : base(message)
    {
    }

    internal WgpuException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
