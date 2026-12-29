using Sia.Graphics;
using Sia.Shader.Artifacts;
using Sia.Shader.Layout;

namespace Sia.WebGPU;

public sealed partial class WgpuGraphicsDevice
{
    protected override ShaderTarget Target => ShaderTarget.Wgsl;

    protected override NativePipeline CreateComputeCore(ShaderArtifact shader)
    {
        var size = shader.Entry.Workgroup!.Value;
        if (size.X > _limits.MaxComputeWorkgroupSizeX || size.Y > _limits.MaxComputeWorkgroupSizeY
            || size.Z > _limits.MaxComputeWorkgroupSizeZ
            || (ulong)size.X * size.Y * size.Z > _limits.MaxComputeInvocationsPerWorkgroup)
            throw new NotSupportedException($"Workgroup {size} exceeds the WebGPU device limits.");
        return new Pipeline(this, shader);
    }

    protected override NativePipeline CreateRenderCore(ShaderArtifact vertex, ShaderArtifact fragment, Format color)
        => new Pipeline(this, vertex, fragment, color);

    private sealed unsafe class Pipeline : NativePipeline
    {
        private readonly WgpuGraphicsDevice _device;
        private readonly Group[] _groups;
        private WgpuHandle<WGPUComputePipeline> _compute;
        private WgpuHandle<WGPURenderPipeline> _render;

        public Pipeline(WgpuGraphicsDevice device, ShaderArtifact first, ShaderArtifact? fragment = null,
            Format color = default)
        {
            _device = device;
            var groupCount = 0u;
            foreach (var binding in first.Bindings.Span) {
                if (binding.Group >= device._limits.MaxBindGroups
                    || binding.Index >= device._limits.MaxBindingsPerBindGroup)
                    throw new NotSupportedException($"Binding {binding.Group}:{binding.Index} exceeds the WebGPU device limits.");
                groupCount = System.Math.Max(groupCount, binding.Group + 1);
            }
            if (fragment == null) {
                ValidateSampling(first.Bindings.Span, ShaderVisibility.Compute);
            }
            else {
                ValidateSampling(first.Bindings.Span, ShaderVisibility.Vertex);
                ValidateSampling(first.Bindings.Span, ShaderVisibility.Fragment);
            }
            _groups = new Group[groupCount];
            WgpuHandle<WGPUPipelineLayout> layout = default;
            WgpuHandle<WGPUShaderModule> module = default;
            try {
                layout = CreateLayout(first);
                module = Wgpu.CreateWgslShaderModule(device.Device, first.Code.Span);
                using var entry = WgpuOwnedString.Create(first.Entry.Name);
                if (fragment == null) {
                    var desc = WGPUComputePipelineDescriptor.Default;
                    desc.Layout = layout.Pointer;
                    desc.Compute.Module = module.Pointer;
                    desc.Compute.EntryPoint = entry.View;
                    _compute = Wgpu.CreateComputePipeline(device.Device, desc);
                }
                else {
                    _render = CreateRender(layout, module, entry.View, fragment, color);
                }
            }
            catch {
                Dispose();
                throw;
            }
            finally {
                Wgpu.Release(ref module);
                Wgpu.Release(ref layout);
            }
        }

        private void ValidateSampling(ReadOnlySpan<PhysicalBinding> bindings, ShaderVisibility stage)
        {
            var textures = 0u;
            var samplers = 0u;
            foreach (var binding in bindings) {
                if ((binding.Visibility & stage) == 0) continue;
                if (binding.Kind == BindingKind.Texture2D && ++textures > _device._limits.MaxSampledTexturesPerShaderStage
                    || binding.Kind == BindingKind.Sampler && ++samplers > _device._limits.MaxSamplersPerShaderStage)
                    throw new NotSupportedException($"Too many WebGPU {binding.Kind} bindings for {stage}.");
            }
        }

        private WgpuHandle<WGPURenderPipeline> CreateRender(WgpuHandle<WGPUPipelineLayout> layout,
            WgpuHandle<WGPUShaderModule> vertex, WGPUStringView entry, ShaderArtifact fragment, Format color)
        {
            using var name = WgpuOwnedString.Create(fragment.Entry.Name);
            var module = Wgpu.CreateWgslShaderModule(_device.Device, fragment.Code.Span);
            try {
                var target = WGPUColorTargetState.Default;
                target.Format = ToNative(color);
                var stage = WGPUFragmentState.Default;
                stage.Module = module.Pointer;
                stage.EntryPoint = name.View;
                stage.TargetCount = 1;
                stage.Targets = &target;

                var desc = WGPURenderPipelineDescriptor.Default;
                desc.Layout = layout.Pointer;
                desc.Vertex.Module = vertex.Pointer;
                desc.Vertex.EntryPoint = entry;
                desc.Primitive.Topology = WGPUPrimitiveTopology.TriangleList;
                desc.Fragment = &stage;
                return Wgpu.CreateRenderPipeline(_device.Device, desc);
            }
            finally {
                Wgpu.Release(ref module);
            }
        }

        private WgpuHandle<WGPUPipelineLayout> CreateLayout(ShaderArtifact shader)
        {
            var layouts = stackalloc WGPUBindGroupLayout*[_groups.Length];
            var bindings = shader.Bindings.Span;
            var logical = shader.Layout.GetBindings();
            var entries = bindings.Length <= 16
                ? stackalloc WGPUBindGroupLayoutEntry[bindings.Length]
                : new WGPUBindGroupLayoutEntry[bindings.Length];
            var dynamicSlots = _device._limits.MaxDynamicUniformBuffersPerPipelineLayout;
            // Explicit layouts keep unused slots and sparse group numbers stable across shader stages.
            for (var group = 0; group < _groups.Length; group++) {
                var map = new List<GroupEntry>();
                var uniforms = 0;
                for (var i = 0; i < bindings.Length; i++) {
                    if (bindings[i].Group != group) continue;
                    entries[map.Count] = LayoutEntry(bindings[i], logical[i]);
                    if (bindings[i].Kind == BindingKind.UniformBuffer) uniforms++;
                    map.Add(new(i, bindings[i].Index));
                }
                if (uniforms > dynamicSlots) uniforms = 0;
                if (uniforms != 0) {
                    // SetBindGroup takes dynamic offsets in increasing binding order.
                    map.Sort(static (a, b) => a.Binding.CompareTo(b.Binding));
                    var size = 0;
                    for (var i = 0; i < map.Count; i++) {
                        var binding = logical[map[i].Resource];
                        if (binding.Kind != BindingKind.UniformBuffer) continue;
                        var offset = Align(size, _device.UniformAlignment);
                        if (binding.Data!.ByteSize > k_StagingSize - offset) {
                            uniforms = 0;
                            break;
                        }
                        map[i] = map[i] with { UniformOffset = offset };
                        size = offset + binding.Data.ByteSize;
                    }
                    if (uniforms != 0) {
                        _groups[group].UniformBytes = size;
                        dynamicSlots -= (uint)uniforms;
                        for (var i = 0; i < map.Count; i++) {
                            if (entries[i].Buffer.Type == WGPUBufferBindingType.Uniform)
                                entries[i].Buffer.HasDynamicOffset = 1;
                        }
                    }
                }
                _groups[group].Entries = map.ToArray();
                _groups[group].Offsets = new uint[uniforms];
                _groups[group].Previous = new BoundResource[map.Count];
                fixed (WGPUBindGroupLayoutEntry* data = entries) {
                    var desc = WGPUBindGroupLayoutDescriptor.Default;
                    desc.EntryCount = (nuint)map.Count;
                    desc.Entries = data;
                    _groups[group].Layout = Wgpu.CreateBindGroupLayout(_device.Device, desc);
                    layouts[group] = _groups[group].Layout.Pointer;
                }
            }
            var pipeline = WGPUPipelineLayoutDescriptor.Default;
            pipeline.BindGroupLayoutCount = (nuint)_groups.Length;
            pipeline.BindGroupLayouts = layouts;
            return Wgpu.CreatePipelineLayout(_device.Device, pipeline);
        }

        private WGPUBindGroupLayoutEntry LayoutEntry(PhysicalBinding binding, BindingInfo info)
        {
            var entry = WGPUBindGroupLayoutEntry.Default;
            entry.Binding = binding.Index;
            entry.Visibility = (WGPUShaderStage)binding.Visibility;
            switch (binding.Kind) {
                case BindingKind.StorageBuffer:
                    if (info.Access != BindingAccess.Read && binding.Visibility.HasFlag(ShaderVisibility.Vertex))
                        throw new NotSupportedException($"Unsupported WebGPU storage at slot {binding.Slot.Index}.");
                    entry.Buffer.Type = info.Access == BindingAccess.Read
                        ? WGPUBufferBindingType.ReadOnlyStorage : WGPUBufferBindingType.Storage;
                    entry.Buffer.MinBindingSize = binding.MinimumSize;
                    break;
                case BindingKind.UniformBuffer:
                    if (info.Data!.ByteSize % 4 != 0)
                        throw new NotSupportedException($"Unsupported WebGPU constants at slot {binding.Slot.Index}.");
                    entry.Buffer.Type = WGPUBufferBindingType.Uniform;
                    entry.Buffer.MinBindingSize = binding.MinimumSize;
                    break;
                case BindingKind.Texture2D:
                    entry.Texture.SampleType = WGPUTextureSampleType.Float;
                    entry.Texture.ViewDimension = WGPUTextureViewDimension._2D;
                    break;
                case BindingKind.Sampler:
                    entry.Sampler.Type = WGPUSamplerBindingType.Filtering;
                    break;
                default:
                    throw new NotSupportedException($"Unsupported WebGPU binding {binding.Kind}.");
            }
            return entry;
        }

        public override IDisposable? Bind(WgpuGraphicsCommands commands, ReadOnlySpan<BoundResource> resources,
            RenderTarget? target)
        {
            // Binding a read slice may record a copy, which must precede the native pass.
            try {
                foreach (ref var group in _groups.AsSpan())
                    _device.PrepareGroup(commands.Encoder, ref group, resources);
                if (target is { } color)
                    Wgpu.SetRenderPipeline(commands.BeginRenderPass(color), _render);
                else
                    Wgpu.SetComputePipeline(commands.BeginComputePass(), _compute);

                for (var i = 0; i < _groups.Length; i++) {
                    ref readonly var group = ref _groups[i];
                    var handle = group.Transient.IsNull ? group.Cached : group.Transient;
                    if (target.HasValue)
                        Wgpu.SetBindGroup(commands.RenderPass, (uint)i, handle, group.Offsets);
                    else
                        Wgpu.SetBindGroup(commands.ComputePass, (uint)i, handle, group.Offsets);
                }
                return null;
            }
            finally {
                // Encoding retains each group, which in turn retains its resources.
                foreach (ref var group in _groups.AsSpan())
                    Wgpu.Release(ref group.Transient);
            }
        }

        public override void Dispose()
        {
            Wgpu.Release(ref _compute);
            Wgpu.Release(ref _render);
            foreach (ref var group in _groups.AsSpan()) {
                Wgpu.Release(ref group.Cached);
                Wgpu.Release(ref group.Layout);
            }
        }
    }
}
