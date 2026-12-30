namespace Sia.Shader.Layout;

public readonly record struct BindingSlot(int Index);

public enum BindingKind
{
    StorageBuffer,
    UniformBuffer,
    Texture2D,
    Sampler
}

public enum BindingAccess
{
    Read,
    Write,
    ReadWrite
}

public readonly record struct BindingInfo(
    BindingSlot Slot,
    BindingKind Kind,
    BindingAccess Access,
    DataLayout? Data);
