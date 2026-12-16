#if !BROWSER
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Sia.WebGPU;

public static partial class Wgpu
{
    private static async ValueTask<WgpuHandle<WGPUBuffer>> CreateCheckedBufferAsync(
        WgpuHandle<WGPUDevice> device, WGPUBufferDescriptor descriptor)
    {
        // An error buffer can have a non-null mapping. Verify creation before exposing it.
        unsafe {
            var pointer = GetPointer(device);
            WgpuUnsafe.wgpuDevicePushErrorScope(pointer, WGPUErrorFilter.Internal);
            WgpuUnsafe.wgpuDevicePushErrorScope(pointer, WGPUErrorFilter.OutOfMemory);
            WgpuUnsafe.wgpuDevicePushErrorScope(pointer, WGPUErrorFilter.Validation);
        }

        WgpuHandle<WGPUBuffer> buffer;
        Exception? failure;
        try {
            buffer = CreateBuffer(device, descriptor);
        }
        finally {
            // Dawn keeps a per-thread stack. Pop every scope before the first await.
            var validation = PopErrorScope(device);
            var memory = PopErrorScope(device);
            var backend = PopErrorScope(device);
            var validationError = await validation.ConfigureAwait(false);
            var memoryError = await memory.ConfigureAwait(false);
            var internalError = await backend.ConfigureAwait(false);
            failure = validationError ?? memoryError ?? internalError;
        }
        if (failure == null) return buffer;
        DestroyBuffer(buffer);
        Release(ref buffer);
        throw failure;
    }

    private static unsafe Task<Exception?> PopErrorScope(WgpuHandle<WGPUDevice> device)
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
    private static unsafe void OnPopErrorScope(WGPUPopErrorScopeStatus status, WGPUErrorType type,
        WGPUStringView message, void* userdata1, void* userdata2)
    {
        var state = AsyncRequestState<Exception?>.FromUserData(userdata1);
        try {
            state.TrySetResult(status == WGPUPopErrorScopeStatus.Success && type == WGPUErrorType.NoError
                ? null
                : CreateRequestException("CreateBuffer",
                    status == WGPUPopErrorScopeStatus.Success ? type.ToString() : status.ToString(), message));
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
