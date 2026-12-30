using Sia.Shader;
using Sia.Shader.Layout;

namespace Sia.RenderGraph;

public readonly record struct ComputeParameter(
    RenderGraphAccess Access,
    RenderGraphBufferUsage Usage = RenderGraphBufferUsage.Storage);

public sealed class ComputeKernel
{
    public string Name { get; }
    public IReadOnlyList<ComputeParameter> Parameters { get; }
    public ShaderLayout? Layout { get; }
    public WorkgroupSize? Workgroup { get; }

    public static ComputeKernel FromShader(in ShaderEntry entry, ShaderLayout layout)
    {
        if (entry.Stage != ShaderStage.Compute || entry.Workgroup is not { X: > 0, Y: > 0, Z: > 0 })
            throw new ArgumentException("Expected a compute entry with a nonempty workgroup.", nameof(entry));
        return new ComputeKernel(entry.Name, layout, entry.Workgroup);
    }

    public ComputeKernel(
        string entryPoint,
        ShaderLayout layout,
        WorkgroupSize? workgroup = null)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentException.ThrowIfNullOrWhiteSpace(entryPoint);
        if (workgroup is { X: 0 } or { Y: 0 } or { Z: 0 })
            throw new ArgumentOutOfRangeException(nameof(workgroup));

        var bindings = layout.GetBindings();
        var parameters = new ComputeParameter[bindings.Length];
        for (var i = 0; i < bindings.Length; i++) {
            ref readonly var binding = ref bindings[i];
            if (binding.Kind is not (BindingKind.StorageBuffer or BindingKind.UniformBuffer))
                throw new NotSupportedException($"Expected a buffer at slot {binding.Slot.Index}.");
            parameters[i] = new(binding.Access.ToRenderGraphAccess(), binding.Kind.ToRenderGraphUsage());
        }
        Name = entryPoint;
        Layout = layout;
        Workgroup = workgroup;
        Parameters = Array.AsReadOnly(parameters);
    }

    public ComputeKernel(string name, params ReadOnlySpan<ComputeParameter> parameters)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        foreach (var parameter in parameters) {
            if (!Enum.IsDefined(parameter.Access) ||
                parameter.Usage is not (RenderGraphBufferUsage.Storage or RenderGraphBufferUsage.Uniform) ||
                (parameter.Usage == RenderGraphBufferUsage.Uniform && parameter.Access != RenderGraphAccess.Read))
                throw new ArgumentException("Expected storage or read-only uniform access.", nameof(parameters));
        }
        Name = name;
        Parameters = Array.AsReadOnly(parameters.ToArray());
    }

    public ComputeKernel(
        string name,
        WorkgroupSize workgroup,
        ReadOnlySpan<ComputeParameter> parameters)
        : this(name, parameters)
    {
        if (workgroup is not { X: > 0, Y: > 0, Z: > 0 })
            throw new ArgumentOutOfRangeException(nameof(workgroup));
        Workgroup = workgroup;
    }
}

public readonly record struct ComputeBinding(
    RenderGraphBufferHandle Buffer,
    RenderGraphBufferRange Range = default)
{
    public static implicit operator ComputeBinding(RenderGraphBufferHandle buffer) => new(buffer);
}

public enum ComputeCommandKind { Clear, Copy, Dispatch, DispatchIndirect }

public readonly record struct ComputeCommand(
    ComputeCommandKind Kind,
    ComputeKernel? Kernel,
    CompiledRenderGraphPass Pass,
    int Level);

public readonly record struct ComputePlanId(long Value);

public sealed class ComputePlan
{
    private static long s_NextId;

    internal ComputePlan(CompiledRenderGraph graph, ComputeCommand[] commands, ComputeGraph.CommandSnapshot recording)
    {
        Graph = graph;
        Commands = Array.AsReadOnly(commands);
        Recording = recording;
    }

    internal ComputeGraph.CommandSnapshot Recording { get; }

    public ComputePlanId Id { get; } = new(Interlocked.Increment(ref s_NextId));
    public CompiledRenderGraph Graph { get; }
    public IReadOnlyList<ComputeCommand> Commands { get; }

    public void ValidateBufferAlignment(uint alignment)
    {
        ArgumentOutOfRangeException.ThrowIfZero(alignment);
        foreach (var buffer in Graph.Buffers) {
            if (buffer.Lifetime.IsUsed && buffer.Descriptor.Size % alignment != 0)
                throw new NotSupportedException($"Buffer '{buffer.Descriptor.Name}' requires {alignment}-byte alignment.");
        }
        foreach (var command in Commands) {
            foreach (var access in command.Pass.Buffers) {
                if (access.Range.Offset % alignment != 0 || access.Range.Size % alignment != 0)
                    throw new NotSupportedException($"Pass '{command.Pass.Name}' requires {alignment}-byte aligned ranges.");
            }
        }
    }
}
