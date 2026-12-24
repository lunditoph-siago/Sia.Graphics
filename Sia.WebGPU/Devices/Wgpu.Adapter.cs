using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Sia.WebGPU;

public static partial class Wgpu
{
    /// <summary>Prefer Core. Retry once with Compatibility if no Core adapter is available.</summary>
    public static WgpuHandle<WGPUAdapter> RequestAdapter(
        WgpuHandle<WGPUInstance> instance,
        CancellationToken cancellationToken = default)
    {
        if (OperatingSystem.IsBrowser())
            throw new PlatformNotSupportedException("Use RequestAdapterAsync in the browser.");
        return RequestAdapterAsync(instance, cancellationToken).GetAwaiter().GetResult();
    }

    /// <summary>Submit the supplied options exactly once.</summary>
    public static WgpuHandle<WGPUAdapter> RequestAdapter(
        WgpuHandle<WGPUInstance> instance,
        in WGPURequestAdapterOptions options,
        CancellationToken cancellationToken = default)
    {
        if (OperatingSystem.IsBrowser())
            throw new PlatformNotSupportedException("Use RequestAdapterAsync in the browser.");
        return RequestAdapterAsync(instance, in options, cancellationToken).GetAwaiter().GetResult();
    }

    /// <summary>Prefer Core. Retry once with Compatibility if no Core adapter is available.</summary>
    public static Task<WgpuHandle<WGPUAdapter>> RequestAdapterAsync(
        WgpuHandle<WGPUInstance> instance,
        CancellationToken cancellationToken = default)
        => RequestDefaultAdapterAsync(instance, default, cancellationToken);

    internal static async Task<WgpuHandle<WGPUAdapter>> RequestDefaultAdapterAsync(
        WgpuHandle<WGPUInstance> instance, WgpuHandle<WGPUSurface> surface, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var options = WGPURequestAdapterOptions.Default;
        unsafe { options.CompatibleSurface = surface.Pointer; }
        // The second request can outlive the caller's original instance reference.
        var retained = Retain(instance);
        try {
            options.FeatureLevel = WGPUFeatureLevel.Core;
            var core = await RequestAdapterOnceAsync(retained, in options, cancellationToken)
                .ConfigureAwait(OperatingSystem.IsBrowser());
            if (core.Status != WGPURequestAdapterStatus.Unavailable) return core.GetOrThrow();

            options.FeatureLevel = WGPUFeatureLevel.Compatibility;
            var compatibility = await RequestAdapterOnceAsync(retained, in options, cancellationToken)
                .ConfigureAwait(OperatingSystem.IsBrowser());
            return compatibility.GetOrThrow(core);
        }
        finally {
            Release(ref retained);
        }
    }

    /// <summary>Submit the supplied options exactly once, including any native extension chain.</summary>
    public static Task<WgpuHandle<WGPUAdapter>> RequestAdapterAsync(
        WgpuHandle<WGPUInstance> instance,
        in WGPURequestAdapterOptions options,
        CancellationToken cancellationToken = default)
    {
        return UnwrapAsync(RequestAdapterOnceAsync(instance, in options, cancellationToken));

        static async Task<WgpuHandle<WGPUAdapter>> UnwrapAsync(Task<AdapterResult> request)
            => (await request.ConfigureAwait(OperatingSystem.IsBrowser())).GetOrThrow();
    }

    private readonly record struct AdapterResult(
        WGPURequestAdapterStatus Status, WgpuHandle<WGPUAdapter> Adapter, string? Message)
    {
        public WgpuHandle<WGPUAdapter> GetOrThrow(AdapterResult? core = null)
        {
            if (!Adapter.IsNull) return Adapter;
            var error = Failure();
            if (core is not { } previous) throw error;
            var first = previous.Failure();
            throw new WgpuException($"Core: {first.Message} Compatibility: {error.Message}",
                new AggregateException(first, error));
        }

        private WgpuException Failure() => CreateRequestException("RequestAdapter", Status.ToString(), Message);
    }

    private static unsafe Task<AdapterResult> RequestAdapterOnceAsync(
        WgpuHandle<WGPUInstance> instance, in WGPURequestAdapterOptions options, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var state = AsyncRequestState<AdapterResult>.Create();
        try {
            var callbackInfo = new WGPURequestAdapterCallbackInfo {
                Mode = WGPUCallbackMode.AllowSpontaneous,
                Callback = (delegate* unmanaged[Cdecl]<WGPURequestAdapterStatus, WGPUAdapter*, WGPUStringView, void*, void*, void>)
                    (delegate* unmanaged[Cdecl]<WGPURequestAdapterStatus, WGPUAdapter*, WgpuCallbackMessage, void*, void*, void>)&OnRequestAdapter,
                Userdata1 = state.UserData,
            };
            fixed (WGPURequestAdapterOptions* pointer = &options) {
                WgpuUnsafe.wgpuInstanceRequestAdapter(GetPointer(instance), pointer, callbackInfo);
            }
            return AwaitRequestAsync(state.Task, cancellationToken, static result => {
                var adapter = result.Adapter;
                Release(ref adapter);
            });
        }
        catch {
            state.Dispose();
            throw;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe void OnRequestAdapter(WGPURequestAdapterStatus status, WGPUAdapter* adapter,
        WgpuCallbackMessage message, void* userdata1, void* userdata2)
    {
        using var state = AsyncRequestState<AdapterResult>.FromUserData(userdata1);
        var handle = WgpuHandle<WGPUAdapter>.FromOptionalPointer(adapter);
        if (status == WGPURequestAdapterStatus.Success && !handle.IsNull) {
            state.TrySetResult(new(status, handle, null));
            return;
        }

        Release(ref handle);
        state.TrySetResult(new(status, default, WgpuStringViewText.ToString(ReadCallbackMessage(message))));
    }

    public static unsafe bool HasFeature(WgpuHandle<WGPUAdapter> adapter, WGPUFeatureName feature) =>
        WgpuUnsafe.wgpuAdapterHasFeature(GetPointer(adapter), feature) != 0;

    public static unsafe WGPUFeatureName[] GetFeatures(WgpuHandle<WGPUAdapter> adapter)
    {
        var pointer = GetPointer(adapter);
        var features = WGPUSupportedFeatures.Default;
        try {
            WgpuUnsafe.wgpuAdapterGetFeatures(pointer, &features);
            return CopyNativeArray(features.Features, features.FeatureCount);
        }
        finally {
            WgpuUnsafe.wgpuSupportedFeaturesFreeMembers(features);
        }
    }

    public static unsafe WGPULimits GetLimits(WgpuHandle<WGPUAdapter> adapter)
    {
        var limits = WGPULimits.Default;
        if (WgpuUnsafe.wgpuAdapterGetLimits(GetPointer(adapter), &limits) != WGPUStatus.Success) {
            throw new WgpuException("WebGPU failed to report the adapter limits.");
        }
        return limits;
    }

    public static unsafe WgpuAdapterInfo GetAdapterInfo(WgpuHandle<WGPUAdapter> adapter)
    {
        var pointer = GetPointer(adapter);
        var info = WGPUAdapterInfo.Default;
        try {
            if (WgpuUnsafe.wgpuAdapterGetInfo(pointer, &info) != WGPUStatus.Success) {
                throw new WgpuException("WebGPU failed to report the adapter information.");
            }
            return new(
                WgpuStringViewText.ToString(info.Vendor),
                WgpuStringViewText.ToString(info.Architecture),
                WgpuStringViewText.ToString(info.Device),
                WgpuStringViewText.ToString(info.Description),
                info.BackendType, info.AdapterType, info.VendorID, info.DeviceID,
                info.SubgroupMinSize, info.SubgroupMaxSize);
        }
        finally {
            WgpuUnsafe.wgpuAdapterInfoFreeMembers(info);
        }
    }
}
