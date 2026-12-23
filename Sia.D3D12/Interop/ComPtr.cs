using System.Runtime.InteropServices;

namespace Sia.D3D12;

/// <summary>Owns one COM reference. Keep GPU resources alive through completion of their last submission.</summary>
public sealed unsafe class ComPtr<T> : SafeHandle where T : unmanaged, IComObject
{
    private ComPtr(T* pointer) : base(0, ownsHandle: true) => SetHandle((nint)pointer);

    public override bool IsInvalid => handle == 0;

    /// <summary>Takes ownership of an existing reference, without calling AddRef.</summary>
    public static ComPtr<T> Attach(T* pointer)
        => pointer == null ? throw new ArgumentNullException(nameof(pointer)) : new(pointer);

    /// <summary>Creates an independent reference to a borrowed interface.</summary>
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

    // Keep the SafeHandle alive during unmanaged calls, including a concurrent Dispose.
    internal readonly ref struct Lease
    {
        private readonly ComPtr<T>? _owner;
        public T* Pointer { get; }

        internal Lease(ComPtr<T> owner)
        {
            var acquired = false;
            owner.DangerousAddRef(ref acquired);
            _owner = owner;
            Pointer = (T*)owner.DangerousGetHandle();
        }

        public void Dispose() => _owner?.DangerousRelease();
    }
}
