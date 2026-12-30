namespace Sia.WebGPU;

public readonly unsafe record struct WgpuHandle<T>(nint Handle)
    where T : unmanaged
{
    public bool IsNull => Handle == 0;

    public nint DangerousGetHandle() => Handle;

    public T* Pointer => (T*)Handle;

    public static WgpuHandle<T> FromPointer(T* pointer)
    {
        if (pointer == null) {
            throw new WgpuException($"WebGPU returned a null {typeof(T).Name} handle.");
        }

        return new WgpuHandle<T>((nint)pointer);
    }

    public static WgpuHandle<T> FromOptionalPointer(T* pointer) =>
        new((nint)pointer);

    public override string ToString() => IsNull
        ? $"{typeof(T).Name}<null>"
        : $"{typeof(T).Name}#0x{Handle:X}";
}
