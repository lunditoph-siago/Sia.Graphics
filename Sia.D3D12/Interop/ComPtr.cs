using System.Runtime.InteropServices;

namespace Sia.D3D12;

public sealed unsafe class ComPtr<T> : SafeHandle where T : unmanaged, IComObject
{
    private ComPtr(T* pointer) : base(0, ownsHandle: true) => SetHandle((nint)pointer);

    public override bool IsInvalid => handle == 0;

    public static ComPtr<T> Attach(T* pointer)
        => pointer == null ? throw new ArgumentNullException(nameof(pointer)) : new(pointer);

    public static ComPtr<T> Retain(T* pointer)
    {
        if (pointer == null) throw new ArgumentNullException(nameof(pointer));
        ((IUnknown*)pointer)->AddRef();
        return new(pointer);
    }

    public ComPtr<TInterface> QueryInterface<TInterface>() where TInterface : unmanaged, IComObject
    {
        using var source = Borrow();
        var iid = TInterface.Iid;
        void* result;
        Dx12.Check(((IUnknown*)source.Pointer)->QueryInterface(&iid, &result));
        return ComPtr<TInterface>.Attach((TInterface*)result);
    }

    protected override bool ReleaseHandle()
    {
        ((IUnknown*)handle)->Release();
        return true;
    }

    internal Lease Borrow() => new(this);

    internal readonly ref struct Lease
    {
        private readonly ComPtr<T>? _owner;
        public T* Pointer { get; }

        internal Lease(ComPtr<T> owner)
        {
            var acquired = false;
            // Keep the handle alive if another thread calls Dispose during the native call.
            owner.DangerousAddRef(ref acquired);
            _owner = owner;
            Pointer = (T*)owner.DangerousGetHandle();
        }

        public void Dispose() => _owner?.DangerousRelease();
    }
}
