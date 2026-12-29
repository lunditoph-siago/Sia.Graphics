using Sia.RenderGraph;
using Sia.Shader.Artifacts;
using Sia.Shader.Layout;

namespace Sia.Graphics.Compute;

public readonly record struct ComputeBufferBinding(string Name, uint Group, uint Binding, uint MinimumSize,
    RenderGraphBufferUsage Usage, RenderGraphAccess Access);

public sealed class CompiledComputeShader
{
    public CompiledComputeCoroutine? Wavefront { get; internal init; }
    public ComputeKernel Kernel { get; }
    public string EntryPoint { get; }
    public WorkgroupSize WorkgroupSize { get; }
    public IReadOnlyList<ComputeBufferBinding> Bindings { get; }
    public string Wgsl { get; }

    public CompiledComputeShader(ComputeStageArtifact stage)
    {
        ArgumentNullException.ThrowIfNull(stage);
        EntryPoint = stage.EntryPoint;
        Wgsl = stage.Wgsl;
        WorkgroupSize = stage.WorkgroupSize;
        Bindings = stage.Bindings.Select(static b => new ComputeBufferBinding(b.Name, b.Group, b.Binding,
            b.MinimumSize, ComputeKernelExtensions.Usage(b.Kind), ComputeKernelExtensions.Access(b.Access))).ToArray();
        Kernel = new(EntryPoint, WorkgroupSize,
            [.. Bindings.Select(static b => new ComputeParameter(b.Access, b.Usage))]);
    }
}
