using Sia.RenderGraph;

namespace Sia.WebGPU;

public interface IWgpuComputeLoop : IDisposable
{
    void Encode(WgpuRenderGraphPassContext context, (uint X, uint Y, uint Z) groups,
        bool first, WgpuHandle<WGPUBuffer> status);
}

public sealed unsafe class WgpuComputeKernel : IDisposable
{
    private readonly WgpuHandle<WGPUDevice> _device;
    private readonly WGPULimits _limits;
    private readonly uint[] _bindings;
    private WgpuHandle<WGPUComputePipeline> _pipeline;
    private WgpuHandle<WGPUBindGroupLayout> _layout;
    private IWgpuComputeLoop? _loop;

    internal bool IsLoop => _loop is not null;

    public WgpuComputeKernel(WgpuHandle<WGPUDevice> device, IWgpuComputeLoop loop)
    {
        ArgumentNullException.ThrowIfNull(loop);
        _device = device;
        _bindings = [];
        try {
            _limits = Wgpu.GetLimits(device);
            _loop = loop;
        }
        catch {
            loop.Dispose();
            throw;
        }
    }

    public WgpuComputeKernel(
        WgpuHandle<WGPUDevice> device, string wgsl, string? entryPoint,
        params ReadOnlySpan<uint> bindings)
    {
        if (entryPoint is not null) ArgumentException.ThrowIfNullOrWhiteSpace(entryPoint);
        _bindings = bindings.ToArray();
        if (_bindings.Distinct().Count() != bindings.Length)
            throw new ArgumentException("Duplicate group zero binding.", nameof(bindings));
        _device = device;
        _limits = Wgpu.GetLimits(device);
        foreach (var binding in bindings)
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(binding, _limits.MaxBindingsPerBindGroup, nameof(bindings));

        using var entry = WgpuOwnedString.Create(entryPoint);
        var module = Wgpu.CreateWgslShaderModule(device, wgsl, entryPoint);
        try {
            var descriptor = WGPUComputePipelineDescriptor.Default;
            descriptor.Compute.Module = module.Pointer;
            descriptor.Compute.EntryPoint = entry.View;
            _pipeline = Wgpu.CreateComputePipeline(device, descriptor);
            if (bindings.Length != 0)
                _layout = Wgpu.GetBindGroupLayout(_pipeline, 0);
        }
        catch {
            Dispose();
            throw;
        }
        finally {
            Wgpu.Release(ref module);
        }
    }

    internal WgpuRenderGraphPassHandler CreateHandler(
        ComputeCommand command, Func<int, (uint X, uint Y, uint Z)> workgroups)
    {
        ObjectDisposedException.ThrowIf(_pipeline.IsNull && !IsLoop, this);
        var pass = command.Pass;
        var count = command.Kernel!.Parameters.Count;
        if (IsLoop && command.Kind != ComputeCommandKind.Dispatch)
            throw new NotSupportedException("A compute loop requires a direct dispatch.");
        if (!IsLoop && _bindings.Length != count)
            throw new ArgumentException($"Wrong binding count for '{pass.Name}'.");
        for (var i = 0; i < count; ++i) {
            var access = pass.Buffers[i];
            var uniform = access.Usage == RenderGraphBufferUsage.Uniform;
            var alignment = uniform ? _limits.MinUniformBufferOffsetAlignment : _limits.MinStorageBufferOffsetAlignment;
            var max = uniform ? _limits.MaxUniformBufferBindingSize : _limits.MaxStorageBufferBindingSize;
            if (access.Range.Offset % alignment != 0 || access.Range.Size > max)
                throw new NotSupportedException(
                    $"WebGPU binding {(IsLoop ? (uint)i : _bindings[i])} in '{pass.Name}' requires offset alignment {alignment} and size <= {max}.");
        }

        return command.Kind == ComputeCommandKind.DispatchIndirect
            ? context => Encode(context, null)
            : context => Encode(context, workgroups(context.Pass.DeclarationIndex));
    }

    private void Encode(WgpuRenderGraphPassContext context, (uint X, uint Y, uint Z)? groups)
    {
        ObjectDisposedException.ThrowIf(_pipeline.IsNull && !IsLoop, this);
        if (_device != context.Execution.Device)
            throw new InvalidOperationException("The compute pipeline belongs to another WebGPU device.");
        if (groups is { } count) {
            var max = Math.Min(65535u, _limits.MaxComputeWorkgroupsPerDimension);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(count.X, max);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(count.Y, max);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(count.Z, max);
            if (_loop is { } loop) {
                var scratch = context.Execution;
                if (scratch.LoopStatus.IsNull)
                    throw new InvalidOperationException("Compute loops require WgpuComputeDevice.SubmitAsync.");
                loop.Encode(context, count, scratch.FirstIteration, scratch.LoopStatus);
                return;
            }
        }

        var group = _bindings.Length == 0 ? default : CreateGroup(context);
        WgpuHandle<WGPUComputePassEncoder> pass = default;
        try {
            pass = context.GetOrBeginComputePass();
            try {
                Bind(pass, group);
                if (groups is { } direct) {
                    Wgpu.DispatchWorkgroups(pass, direct.X, direct.Y, direct.Z);
                }
                else {
                    var args = context.Pass.Buffers[^1];
                    Wgpu.DispatchWorkgroupsIndirect(pass, context.GetBuffer(args.Buffer), args.Range.Offset);
                }
            }
            finally {
                Wgpu.EndComputePass(pass);
            }
        }
        finally {
            Wgpu.Release(ref pass);
            Wgpu.Release(ref group);
        }
    }

    private WgpuHandle<WGPUBindGroup> CreateGroup(WgpuRenderGraphPassContext context)
    {
        Span<WGPUBindGroupEntry> entries = _bindings.Length <= 16
            ? stackalloc WGPUBindGroupEntry[_bindings.Length]
            : new WGPUBindGroupEntry[_bindings.Length];
        for (var i = 0; i < entries.Length; i++) {
            var access = context.Pass.Buffers[i];
            entries[i] = WGPUBindGroupEntry.Default;
            entries[i].Binding = _bindings[i];
            entries[i].Buffer = context.GetBuffer(access.Buffer).Pointer;
            entries[i].Offset = access.Range.Offset;
            entries[i].Size = access.Range.Size;
        }
        return CreateGroup(entries);
    }

    public WgpuHandle<WGPUBindGroup> CreateGroup(ReadOnlySpan<WGPUBindGroupEntry> entries)
    {
        ValidatePipeline();
        if (entries.Length != _bindings.Length)
            throw new ArgumentException("Expected one entry per pipeline binding.", nameof(entries));
        if (entries.IsEmpty) return default;
        fixed (WGPUBindGroupEntry* pointer = entries) {
            var descriptor = WGPUBindGroupDescriptor.Default;
            descriptor.Layout = _layout.Pointer;
            descriptor.EntryCount = (nuint)entries.Length;
            descriptor.Entries = pointer;
            return Wgpu.CreateBindGroup(_device, descriptor);
        }
    }

    public void Bind(WgpuHandle<WGPUComputePassEncoder> pass, WgpuHandle<WGPUBindGroup> group)
    {
        ValidatePipeline();
        if (group.IsNull != (_bindings.Length == 0))
            throw new ArgumentException("Bind group does not match the compute pipeline.", nameof(group));
        Wgpu.SetComputePipeline(pass, _pipeline);
        if (!group.IsNull) Wgpu.SetBindGroup(pass, 0, group);
    }

    private void ValidatePipeline()
    {
        if (IsLoop) throw new InvalidOperationException("A compute loop has no standalone pipeline.");
        ObjectDisposedException.ThrowIf(_pipeline.IsNull, this);
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref _loop, null)?.Dispose();
        Wgpu.Release(ref _layout);
        Wgpu.Release(ref _pipeline);
    }
}
