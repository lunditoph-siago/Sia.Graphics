namespace Sia.WebGPU;

public static unsafe partial class Wgpu
{
    public static WgpuHandle<T> Move<T>(ref WgpuHandle<T> source)
        where T : unmanaged
    {
        var result = source;
        source = default;
        return result;
    }

    /// <summary>Acquire an independent reference. The caller must release it.</summary>
    public static WgpuHandle<T> Retain<T>(WgpuHandle<T> handle)
        where T : unmanaged, IWgpuReference<T>
    {
        T.AddRef(GetPointer(handle));
        return handle;
    }

    public static void Release<T>(ref WgpuHandle<T> handle)
        where T : unmanaged, IWgpuReference<T>
    {
        if (!handle.IsNull)
            T.Release(Move(ref handle).Pointer);
    }
}
