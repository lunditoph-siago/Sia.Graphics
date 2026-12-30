using Sia.Shader.Layout;

namespace Sia.Shader.Artifacts;

public enum ShaderTarget { Dxil, SpirV, Wgsl }
public enum RegisterClass { None, ConstantBuffer, ShaderResource, UnorderedAccess, Sampler }

[Flags]
public enum ShaderVisibility { Vertex = 1, Fragment = 2, Compute = 4 }

public readonly record struct PhysicalBinding(
    BindingSlot Slot, uint Group, uint Index, RegisterClass Register, BindingKind Kind, uint MinimumSize,
    ShaderVisibility Visibility = ShaderVisibility.Compute)
{
    public static RegisterClass RegisterFor(ShaderTarget target, in BindingInfo info)
        => target == ShaderTarget.Dxil ? info.Kind switch {
            BindingKind.UniformBuffer => RegisterClass.ConstantBuffer,
            BindingKind.Sampler => RegisterClass.Sampler,
            BindingKind.StorageBuffer when info.Access != BindingAccess.Read => RegisterClass.UnorderedAccess,
            _ => RegisterClass.ShaderResource
        } : RegisterClass.None;
}
