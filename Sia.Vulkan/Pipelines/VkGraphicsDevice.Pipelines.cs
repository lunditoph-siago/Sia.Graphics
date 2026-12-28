using System.Runtime.InteropServices;
using Sia.Graphics;
using Sia.Shader.Artifacts;
using Sia.Shader.Layout;

namespace Sia.Vulkan;

public sealed partial class VkGraphicsDevice
{
    protected override IDisposable? RenderEmptyCore(VkCommandBuffer commands, in RenderTarget target)
    {
        Recording.Bindings.BeginRenderPass(commands, target);
        Vk.EndRenderPass(commands);
        return null;
    }

    protected override ShaderTarget Target => ShaderTarget.SpirV;

    protected override NativePipeline CreateComputeCore(ShaderArtifact shader)
    {
        var group = shader.Entry.Workgroup!.Value;
        if (group.X > _limits.MaxComputeWorkGroupSize[0] || group.Y > _limits.MaxComputeWorkGroupSize[1]
            || group.Z > _limits.MaxComputeWorkGroupSize[2]
            || (ulong)group.X * group.Y * group.Z > _limits.MaxComputeWorkGroupInvocations)
            throw new NotSupportedException("The workgroup exceeds the Vulkan compute limits.");
        return new Pipeline(this, shader);
    }

    protected override NativePipeline CreateRenderCore(ShaderArtifact vertex, ShaderArtifact fragment, Format color)
        => new Pipeline(this, vertex, fragment, color);

    private VkShaderModule CreateModule(ShaderArtifact shader)
    {
        var words = MemoryMarshal.Cast<byte, uint>(shader.Code.Span);
        if (!BitConverter.IsLittleEndian || shader.Code.Length % 4 != 0 || words.Length < 5
            || words[0] != 0x07230203 || words[1] > _spirvVersion || shader.Entry.Name.Contains('\0'))
            throw new NotSupportedException($"Invalid or unsupported SPIR-V module for '{shader.Entry.Name}'.");
        return Vk.CreateShaderModule(Device, words);
    }

    private sealed class Pipeline : NativePipeline
    {
        private readonly VkGraphicsDevice _device;
        private readonly VkPipelineBindPoint _point;
        private readonly ReadOnlyMemory<PhysicalBinding> _bindings;
        private readonly VkDescriptorSetLayout[] _sets;
        private readonly VkDescriptorPoolSize[] _sizes;
        private const int k_SnapshotsPerPool = 8;
        private readonly List<(VkDescriptorPool Pool, VkDescriptorSet[] Sets)> _pools = [];
        private ulong _serial;
        private int _snapshot;
        private readonly VkPipelineLayout _layout;
        private readonly VkPipeline _pipeline;

        public Pipeline(VkGraphicsDevice device, ShaderArtifact shader, ShaderArtifact? fragment = null, Format color = default)
        {
            _device = device;
            _bindings = shader.Bindings;
            _point = fragment == null ? VkPipelineBindPoint.VK_PIPELINE_BIND_POINT_COMPUTE
                : VkPipelineBindPoint.VK_PIPELINE_BIND_POINT_GRAPHICS;
            var count = 0u;
            foreach (var binding in _bindings.Span) {
                if (binding.Group >= device._limits.MaxBoundDescriptorSets)
                    throw new NotSupportedException($"Vulkan descriptor set {binding.Group} exceeds the device limit.");
                count = Math.Max(count, binding.Group + 1);
            }
            _sets = new VkDescriptorSetLayout[count];
            _sizes = CreatePoolSizes(shader);
            var first = device.CreateModule(shader);
            VkShaderModule second = default;
            try {
                for (var i = 0; i < _sets.Length; i++)
                    _sets[i] = CreateSetLayout((uint)i);
                _layout = Vk.CreatePipelineLayout(device.Device, _sets);
                if (fragment == null)
                    _pipeline = Vk.CreateComputePipeline(device.Device, _layout, first, shader.Entry);
                else {
                    second = device.CreateModule(fragment);
                    _pipeline = device.CreateGraphicsPipeline(_layout, first, shader.Entry.Name,
                        second, fragment.Entry.Name, ImageFormat(color));
                }
            }
            catch {
                Dispose();
                throw;
            }
            finally {
                if (second != default) Vk.DestroyShaderModule(device.Device, second);
                Vk.DestroyShaderModule(device.Device, first);
            }
        }

        private VkDescriptorPoolSize[] CreatePoolSizes(ShaderArtifact shader)
        {
            var features = Vk.GetPhysicalDeviceFeatures(_device.PhysicalDevice);
            ref readonly var limits = ref _device._limits;
            var totals = new Dictionary<VkDescriptorType, uint>();
            var logical = shader.Layout.GetBindings();
            for (var i = 0; i < _bindings.Length; i++) {
                var binding = _bindings.Span[i];
                var type = DescriptorType(binding.Kind);
                var total = binding.Kind switch {
                    BindingKind.StorageBuffer => limits.MaxDescriptorSetStorageBuffers,
                    BindingKind.UniformBuffer => limits.MaxDescriptorSetUniformBuffers,
                    BindingKind.Texture2D => limits.MaxDescriptorSetSampledImages,
                    _ => limits.MaxDescriptorSetSamplers
                };
                if (logical[i].Access != BindingAccess.Read
                    && ((binding.Visibility.HasFlag(ShaderVisibility.Vertex) && features.VertexPipelineStoresAndAtomics == 0)
                    || (binding.Visibility.HasFlag(ShaderVisibility.Fragment) && features.FragmentStoresAndAtomics == 0)))
                    throw new NotSupportedException("Vulkan storage writes are unavailable for this shader stage.");

                var count = totals[type] = totals.GetValueOrDefault(type) + 1;
                if (count > total) throw new NotSupportedException($"Too many Vulkan descriptors for {type}.");
            }
            foreach (var visibility in Enum.GetValues<ShaderVisibility>()) {
                uint images = 0, samplers = 0, resources = 0;
                foreach (var binding in _bindings.Span) {
                    if (!binding.Visibility.HasFlag(visibility)) continue;
                    resources++;
                    if (binding.Kind == BindingKind.Texture2D) images++;
                    if (binding.Kind == BindingKind.Sampler) samplers++;
                }
                if (images > limits.MaxPerStageDescriptorSampledImages || samplers > limits.MaxPerStageDescriptorSamplers
                    || resources > limits.MaxPerStageResources)
                    throw new NotSupportedException($"Too many Vulkan descriptors for the {visibility} stage.");
            }
            return [.. totals.Select(static item => new VkDescriptorPoolSize {
                Type = item.Key, DescriptorCount = checked(item.Value * k_SnapshotsPerPool)
            })];
        }

        private VkDescriptorSetLayout CreateSetLayout(uint group)
        {
            var bindings = new List<VkDescriptorSetLayoutBinding>();
            foreach (var binding in _bindings.Span) {
                if (binding.Group != group) continue;
                var flags = default(VkShaderStageFlags);
                if (binding.Visibility.HasFlag(ShaderVisibility.Compute)) flags |= VkShaderStageFlags.VK_SHADER_STAGE_COMPUTE_BIT;
                if (binding.Visibility.HasFlag(ShaderVisibility.Vertex)) flags |= VkShaderStageFlags.VK_SHADER_STAGE_VERTEX_BIT;
                if (binding.Visibility.HasFlag(ShaderVisibility.Fragment)) flags |= VkShaderStageFlags.VK_SHADER_STAGE_FRAGMENT_BIT;
                bindings.Add(new() {
                    Binding = binding.Index,
                    DescriptorType = DescriptorType(binding.Kind),
                    DescriptorCount = 1,
                    StageFlags = flags
                });
            }
            return Vk.CreateDescriptorSetLayout(_device.Device, CollectionsMarshal.AsSpan(bindings));
        }

        // Interleave descriptor snapshots by frame slot so a new recording never
        // updates a set still referenced by another command buffer.
        private ReadOnlySpan<VkDescriptorSet> NextSets()
        {
            if (_serial != _device._serial) {
                _serial = _device._serial;
                _snapshot = _device._slot;
            }
            var index = _snapshot / k_SnapshotsPerPool;
            if (index == _pools.Count) {
                var sets = new VkDescriptorSet[_sets.Length * k_SnapshotsPerPool];
                var pool = Vk.CreateDescriptorPool(_device.Device, (uint)sets.Length, _sizes);
                try {
                    for (var i = 0; i < sets.Length; i++)
                        sets[i] = Vk.AllocateDescriptorSet(_device.Device, pool, _sets[i % _sets.Length]);
                    _pools.Add((pool, sets));
                }
                catch {
                    Vk.DestroyDescriptorPool(_device.Device, pool);
                    throw;
                }
            }
            var offset = _snapshot % k_SnapshotsPerPool * _sets.Length;
            _snapshot += k_FrameCount;
            return _pools[index].Sets.AsSpan(offset, _sets.Length);
        }

        public override IDisposable? Bind(VkCommandBuffer commands, ReadOnlySpan<BoundResource> resources, RenderTarget? target)
        {
            Vk.BindPipeline(commands, _point, _pipeline);
            var recording = _device.Recording.Bindings;
            if (_sets.Length != 0) {
                var sets = NextSets();
                recording.Write(commands, sets, _bindings.Span, resources);
                Vk.BindDescriptorSets(commands, _point, _layout, 0, sets);
            }
            if (target is { } draw) recording.BeginRenderPass(commands, draw);
            return null;
        }

        public override void End(VkCommandBuffer commands)
        {
            if (_point == VkPipelineBindPoint.VK_PIPELINE_BIND_POINT_GRAPHICS)
                Vk.EndRenderPass(commands);
        }

        public override void Dispose()
        {
            if (_pipeline != default) Vk.DestroyPipeline(_device.Device, _pipeline);
            if (_layout != default) Vk.DestroyPipelineLayout(_device.Device, _layout);
            foreach (var page in _pools) Vk.DestroyDescriptorPool(_device.Device, page.Pool);
            foreach (var set in _sets)
                if (set != default) Vk.DestroyDescriptorSetLayout(_device.Device, set);
        }
    }

    private static VkDescriptorType DescriptorType(BindingKind kind) => kind switch {
        BindingKind.StorageBuffer => VkDescriptorType.VK_DESCRIPTOR_TYPE_STORAGE_BUFFER,
        BindingKind.UniformBuffer => VkDescriptorType.VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER,
        BindingKind.Texture2D => VkDescriptorType.VK_DESCRIPTOR_TYPE_SAMPLED_IMAGE,
        BindingKind.Sampler => VkDescriptorType.VK_DESCRIPTOR_TYPE_SAMPLER,
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
}
