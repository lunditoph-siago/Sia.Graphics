using System.Diagnostics.CodeAnalysis;
using Sia.RenderGraph;

namespace Sia.WebGPU;

public sealed class WgpuRenderGraphBindings(WgpuRenderGraphPlan plan)
{
    private readonly Dictionary<RenderGraphBufferHandle, Binding<WGPUBuffer>> _buffers = [];
    private readonly Dictionary<RenderGraphTextureHandle, Binding<WGPUTexture>> _textures = [];
    private readonly Dictionary<RenderGraphPassHandle, WgpuRenderGraphPassHandler> _handlers = [];
    private long _validatedVersion = -1;
    private bool _executing;

    private readonly record struct Binding<T>(WgpuHandle<T> Handle, bool Validated = false)
        where T : unmanaged;

    public WgpuRenderGraphPlan Plan { get; } = plan ?? throw new ArgumentNullException(nameof(plan));

    internal long Version { get; private set; }

    internal void CheckMutable()
    {
        if (_executing) throw new InvalidOperationException("Cannot change or re-enter an executing graph.");
    }

    internal void SetExecuting(bool executing)
    {
        if (executing) ValidateImportAliases();
        _executing = executing;
    }

    private void ValidateImportAliases()
    {
        if (_validatedVersion == Version) return;
        if (_buffers.Count > 1)
            RenderGraphValidation.ValidateBufferAliases(Plan.Graph, this,
                static (b, h) => b.GetImported(b.Plan.Buffers[h.Index]));
        if (_textures.Count > 1)
            RenderGraphValidation.ValidateTextureAliases(Plan.Graph, this,
                static (b, h) => b.GetImported(b.Plan.Textures[h.Index]));
        _validatedVersion = Version;
    }

    public void Bind(
        RenderGraphBufferHandle buffer,
        WgpuHandle<WGPUBuffer> handle)
    {
        CheckMutable();
        var resource = Plan.Graph.GetBuffer(buffer);
        if (!resource.IsImported) {
            throw new ArgumentException(
                "Only imported render graph buffers can be bound.",
                nameof(buffer));
        }
        if (handle.IsNull) {
            throw new ArgumentException(
                "An imported render graph buffer cannot use a null handle.",
                nameof(handle));
        }

        _buffers[buffer] = new(handle);
        Version++;
    }

    public void Bind(
        RenderGraphTextureHandle texture,
        WgpuHandle<WGPUTexture> handle)
    {
        CheckMutable();
        var resource = Plan.Graph.GetTexture(texture);
        if (!resource.IsImported) {
            throw new ArgumentException(
                "Only imported render graph textures can be bound.",
                nameof(texture));
        }
        if (handle.IsNull) {
            throw new ArgumentException(
                "An imported render graph texture cannot use a null handle.",
                nameof(handle));
        }

        _textures[texture] = new(handle);
        Version++;
    }

    public void SetPassHandler(
        RenderGraphPassHandle pass,
        WgpuRenderGraphPassHandler handler)
    {
        CheckMutable();
        Plan.Graph.GetPass(pass);
        ArgumentNullException.ThrowIfNull(handler);
        _handlers[pass] = handler;
        Version++;
    }

    public void SetComputeHandlers(
        ComputePlan plan,
        Func<ComputeKernel, WgpuComputeKernel> resolve,
        Func<int, (uint X, uint Y, uint Z)> workgroups)
    {
        CheckMutable();
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(resolve);
        ArgumentNullException.ThrowIfNull(workgroups);
        if (plan.Graph != Plan.Graph)
            throw new ArgumentException("Compute plan belongs to another graph.", nameof(plan));
        plan.ValidateBufferAlignment(sizeof(uint));

        var handlers = new WgpuRenderGraphPassHandler[plan.Commands.Count];
        for (var i = 0; i < handlers.Length; ++i) {
            var command = plan.Commands[i];
            var pass = command.Pass;
            switch (command.Kind) {
                case ComputeCommandKind.Clear:
                    handlers[i] = ClearBuffers;
                    break;
                case ComputeCommandKind.Copy:
                    handlers[i] = CopyBuffer;
                    break;
                case ComputeCommandKind.Dispatch:
                case ComputeCommandKind.DispatchIndirect:
                    var kernel = resolve(command.Kernel!) ??
                        throw new InvalidOperationException($"Missing pipeline for '{pass.Name}'.");
                    handlers[i] = kernel.CreateHandler(command, workgroups);
                    break;
                default:
                    throw new NotSupportedException($"Unsupported compute command {command.Kind}.");
            }
        }
        for (var i = 0; i < handlers.Length; ++i)
            SetPassHandler(plan.Commands[i].Pass.Handle, handlers[i]);
    }

    private static void ClearBuffers(WgpuRenderGraphPassContext context)
    {
        foreach (var target in context.Pass.Buffers)
            Wgpu.ClearBuffer(
                context.CommandEncoder,
                context.GetBuffer(target.Buffer),
                target.Range.Offset,
                target.Range.Size);
    }

    private static void CopyBuffer(WgpuRenderGraphPassContext context)
    {
        var source = context.Pass.Buffers[0];
        var target = context.Pass.Buffers[1];
        var from = context.GetBuffer(source.Buffer);
        var to = context.GetBuffer(target.Buffer);
        var size = source.Range.Size;
        if (from != to) {
            Wgpu.CopyBufferToBuffer(
                context.CommandEncoder,
                from,
                source.Range.Offset,
                to,
                target.Range.Offset,
                size);
            return;
        }
        if (source.Buffer != target.Buffer)
            throw new InvalidOperationException("Distinct copy resources cannot alias the same WebGPU buffer.");

        var device = context.Execution.Device;
        var pool = context.Execution.ResourcePool;
        var descriptor = new RenderGraphBufferDescriptor("Copy scratch", size);
        const WGPUBufferUsage usage = WGPUBufferUsage.CopySrc | WGPUBufferUsage.CopyDst;
        var temporary = pool is null
            ? WgpuRenderGraphBufferPlan.Create(device, descriptor, usage)
            : pool.RentBuffer(device, descriptor, usage);
        try {
            Wgpu.CopyBufferToBuffer(
                context.CommandEncoder,
                from,
                source.Range.Offset,
                temporary,
                0,
                size);
            Wgpu.CopyBufferToBuffer(
                context.CommandEncoder,
                temporary,
                0,
                to,
                target.Range.Offset,
                size);
        }
        finally {
            if (pool is null) Wgpu.Release(ref temporary);
            else pool.ReturnBuffer(descriptor, usage, temporary);
        }
    }

    public bool TryGetBuffer(
        RenderGraphBufferHandle buffer,
        out WgpuHandle<WGPUBuffer> handle)
    {
        var found = _buffers.TryGetValue(buffer, out var binding);
        handle = binding.Handle;
        return found;
    }

    public bool TryGetTexture(
        RenderGraphTextureHandle texture,
        out WgpuHandle<WGPUTexture> handle)
    {
        var found = _textures.TryGetValue(texture, out var binding);
        handle = binding.Handle;
        return found;
    }

    internal void MarkValidated(RenderGraphBufferHandle buffer) =>
        _buffers[buffer] = _buffers[buffer] with { Validated = true };

    internal WgpuHandle<WGPUBuffer> GetImported(in WgpuRenderGraphBufferPlan plan)
    {
        var key = plan.Resource.Handle;
        if (!_buffers.TryGetValue(key, out var binding)) {
            throw new InvalidOperationException(
                $"Imported buffer '{plan.Resource.Descriptor.Name}' has not been bound.");
        }
        if (!binding.Validated) {
            plan.ValidateImported(binding.Handle);
            _buffers[key] = binding with { Validated = true };
        }
        return binding.Handle;
    }

    internal WgpuHandle<WGPUTexture> GetImported(in WgpuRenderGraphTexturePlan plan)
    {
        var key = plan.Resource.Handle;
        if (!_textures.TryGetValue(key, out var binding)) {
            throw new InvalidOperationException(
                $"Imported texture '{plan.Resource.Descriptor.Name}' has not been bound.");
        }
        if (!binding.Validated) {
            plan.ValidateImported(binding.Handle);
            _textures[key] = binding with { Validated = true };
        }
        return binding.Handle;
    }

    public bool TryGetHandler(
        RenderGraphPassHandle pass,
        [NotNullWhen(true)] out WgpuRenderGraphPassHandler? handler)
        => _handlers.TryGetValue(pass, out handler);

    public void Clear()
    {
        CheckMutable();
        _buffers.Clear();
        _textures.Clear();
        _handlers.Clear();
        Version++;
    }
}
