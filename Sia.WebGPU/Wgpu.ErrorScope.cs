#if !BROWSER
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Sia.WebGPU;

public static partial class Wgpu
{
    private static async ValueTask<WgpuHandle<WGPUBuffer>> CreateCheckedBufferAsync(
        WgpuHandle<WGPUDevice> device,
        WGPUBufferDescriptor descriptor)
    {
        // An error buffer can have a non-null mapping. Verify creation before exposing it.
        PushBufferErrorScopes(device);
        WgpuHandle<WGPUBuffer> buffer;
        Exception? failure;
        try {
            buffer = CreateBuffer(device, descriptor);
        }
        finally {
            failure = await PopBufferErrorScopesAsync(device).ConfigureAwait(false);
        }

        if (failure is null) return buffer;

        DestroyBuffer(buffer);
        Release(ref buffer);
        throw failure;
    }

    private static unsafe void PushBufferErrorScopes(WgpuHandle<WGPUDevice> device)
    {
        var pointer = GetPointer(device);
        WgpuUnsafe.wgpuDevicePushErrorScope(pointer, WGPUErrorFilter.Internal);
        WgpuUnsafe.wgpuDevicePushErrorScope(pointer, WGPUErrorFilter.OutOfMemory);
        WgpuUnsafe.wgpuDevicePushErrorScope(pointer, WGPUErrorFilter.Validation);
    }

    private static async ValueTask<Exception?> PopBufferErrorScopesAsync(WgpuHandle<WGPUDevice> device)
    {
        // Dawn keeps a per-thread stack. Pop every scope before the first await.
        var validationTask = PopErrorScopeAsync(device);
        var outOfMemoryTask = PopErrorScopeAsync(device);
        var internalTask = PopErrorScopeAsync(device);

        var validation = await validationTask.ConfigureAwait(false);
        var outOfMemory = await outOfMemoryTask.ConfigureAwait(false);
        var internalError = await internalTask.ConfigureAwait(false);
        return validation ?? outOfMemory ?? internalError;
    }

    private static unsafe Task<Exception?> PopErrorScopeAsync(WgpuHandle<WGPUDevice> device)
    {
        var state = AsyncRequestState<Exception?>.Create();
        try {
            var callback = new WGPUPopErrorScopeCallbackInfo {
                Mode = WGPUCallbackMode.AllowSpontaneous,
                Callback = &OnPopErrorScope,
                Userdata1 = state.UserData,
            };
            WgpuUnsafe.wgpuDevicePopErrorScope(GetPointer(device), callback);
        }
        catch (Exception error) {
            state.Dispose();
            state.TrySetResult(error);
        }
        return state.Task;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe void OnPopErrorScope(
        WGPUPopErrorScopeStatus status,
        WGPUErrorType type,
        WGPUStringView message,
        void* userdata1,
        void* userdata2)
    {
        var state = AsyncRequestState<Exception?>.FromUserData(userdata1);
        try {
            if (status == WGPUPopErrorScopeStatus.Success && type == WGPUErrorType.NoError) {
                state.TrySetResult(null);
                return;
            }

            var reason = status == WGPUPopErrorScopeStatus.Success ? type.ToString() : status.ToString();
            state.TrySetResult(CreateRequestException("CreateBuffer", reason, message));
        }
        catch (Exception error) {
            state.TrySetResult(error);
        }
        finally {
            state.Dispose();
        }
    }
}
#endif
