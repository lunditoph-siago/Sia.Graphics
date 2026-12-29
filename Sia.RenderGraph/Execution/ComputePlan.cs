using Sia.Shader;
using Sia.Shader.Layout;

namespace Sia.RenderGraph;

public readonly record struct ComputeParameter(
    RenderGraphAccess Access, RenderGraphBufferUsage Usage = RenderGraphBufferUsage.Storage);

public sealed class ComputeKernel
{
    public string Name { get; }
    public IReadOnlyList<ComputeParameter> Parameters { get; }
    public ShaderLayout? Layout { get; private init; }
    public WorkgroupSize? Workgroup { get; private init; }

    /// <summary>Bind graph buffers in ascending logical slot order, including sparse layouts.</summary>
    public static ComputeKernel FromShader(in ShaderEntry entry, ShaderLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        if (entry.Stage != ShaderStage.Compute || entry.Workgroup is not { X: > 0, Y: > 0, Z: > 0 })
            throw new ArgumentException("Expected a compute entry with a nonempty workgroup.", nameof(entry));

        var bindings = layout.GetBindings();
        var parameters = new ComputeParameter[bindings.Length];
        for (var i = 0; i < bindings.Length; i++) {
            ref readonly var binding = ref bindings[i];
            var usage = binding.Kind switch {
                BindingKind.StorageBuffer => RenderGraphBufferUsage.Storage,
                BindingKind.UniformBuffer => RenderGraphBufferUsage.Uniform,
                _ => throw new NotSupportedException($"Expected a buffer at slot {binding.Slot.Index}.")
            };
            var access = binding.Access switch {
                BindingAccess.Read => RenderGraphAccess.Read,
                BindingAccess.Write => RenderGraphAccess.Write,
                BindingAccess.ReadWrite => RenderGraphAccess.ReadWrite,
                _ => throw new ArgumentOutOfRangeException(nameof(layout))
            };
            parameters[i] = new(access, usage);
        }
        return new ComputeKernel(entry.Name, parameters) { Layout = layout, Workgroup = entry.Workgroup };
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

    internal ComputeKernel(string name, WorkgroupSize workgroup, ReadOnlySpan<ComputeParameter> parameters)
        : this(name, parameters)
    {
        if (workgroup is not { X: > 0, Y: > 0, Z: > 0 })
            throw new ArgumentOutOfRangeException(nameof(workgroup));
        Workgroup = workgroup;
    }
}

public readonly record struct ComputeBinding(RenderGraphBufferHandle Buffer, RenderGraphBufferRange Range = default)
{
    public static implicit operator ComputeBinding(RenderGraphBufferHandle buffer) => new(buffer);
}

public enum ComputeCommandKind { Clear, Copy, Dispatch, DispatchIndirect }

public readonly record struct ComputeCommand(
    ComputeCommandKind Kind, ComputeKernel? Kernel, CompiledRenderGraphPass Pass, int Level);

public readonly record struct ComputePlanId(long Value);

public sealed class ComputePlan
{
    private static long s_NextId;

    internal ComputePlan(CompiledRenderGraph graph, ComputeCommand[] commands)
    {
        Graph = graph;
        Commands = Array.AsReadOnly(commands);
    }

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
