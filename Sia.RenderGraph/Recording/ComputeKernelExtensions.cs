using Sia.Shader.Layout;

namespace Sia.RenderGraph;

public static class ComputeKernelExtensions
{
    public static ComputeKernel ToComputeKernel(this ShaderLayout layout, string entryPoint)
    {
        var parameters = new List<ComputeParameter>();
        foreach (var binding in layout.GetBindings())
            parameters.Add(new(Access(binding.Access), Usage(binding.Kind)));
        return new(entryPoint, [.. parameters]);
    }

    internal static RenderGraphBufferUsage Usage(BindingKind kind) => kind switch {
        BindingKind.UniformBuffer => RenderGraphBufferUsage.Uniform,
        BindingKind.StorageBuffer => RenderGraphBufferUsage.Storage,
        _ => throw new NotSupportedException("The buffer-only compute graph does not accept textures or samplers.")
    };

    internal static RenderGraphAccess Access(BindingAccess access) => access switch {
        BindingAccess.Read => RenderGraphAccess.Read,
        BindingAccess.Write => RenderGraphAccess.Write,
        BindingAccess.ReadWrite => RenderGraphAccess.ReadWrite,
        _ => throw new ArgumentOutOfRangeException(nameof(access))
    };
}
