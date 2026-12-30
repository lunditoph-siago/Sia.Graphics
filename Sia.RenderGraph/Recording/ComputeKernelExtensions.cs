using Sia.Shader.Layout;

namespace Sia.RenderGraph;

public static class ComputeKernelExtensions
{
    public static ComputeKernel ToComputeKernel(
        this ShaderLayout layout,
        string entryPoint,
        WorkgroupSize? workgroup = null)
        => new(entryPoint, layout, workgroup);

    public static RenderGraphBufferUsage ToRenderGraphUsage(this BindingKind kind) => kind switch {
        BindingKind.UniformBuffer => RenderGraphBufferUsage.Uniform,
        BindingKind.StorageBuffer => RenderGraphBufferUsage.Storage,
        _ => throw new NotSupportedException("The buffer-only compute graph does not accept textures or samplers.")
    };

    public static RenderGraphAccess ToRenderGraphAccess(this BindingAccess access) => access switch {
        BindingAccess.Read => RenderGraphAccess.Read,
        BindingAccess.Write => RenderGraphAccess.Write,
        BindingAccess.ReadWrite => RenderGraphAccess.ReadWrite,
        _ => throw new ArgumentOutOfRangeException(nameof(access))
    };
}
