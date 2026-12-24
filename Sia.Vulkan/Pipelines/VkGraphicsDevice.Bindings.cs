using Sia.Graphics;
using Sia.Shader.Artifacts;
using Sia.Shader.Layout;

namespace Sia.Vulkan;

public sealed partial class VkGraphicsDevice
{
    // One descriptor set snapshot per draw/dispatch. The batch retains it through queue completion.
    private sealed unsafe class Bindings(VkGraphicsDevice device) : IDisposable
    {
        private readonly List<VkBufferAllocation> _constants = [];
        private readonly List<VkImageView> _views = [];
        private readonly List<VkSampler> _samplers = [];
        private VkDescriptorPool _pool;
        private VkRenderPass _pass;
        private VkFramebuffer _framebuffer;

        public VkDescriptorSet[] AllocateSets(ReadOnlySpan<VkDescriptorSetLayout> layouts, ReadOnlySpan<VkDescriptorPoolSize> sizes)
        {
            _pool = Vk.CreateDescriptorPool(device.Device, (uint)layouts.Length, sizes);
            var sets = new VkDescriptorSet[layouts.Length];
            for (var i = 0; i < layouts.Length; i++)
                sets[i] = Vk.AllocateDescriptorSet(device.Device, _pool, layouts[i]);
            return sets;
        }

        public void Write(VkCommandBuffer commands, VkDescriptorSet set, in PhysicalBinding binding, in BoundResource value)
        {
            VkDescriptorBufferInfo buffer = default;
            VkDescriptorImageInfo image = default;
            var write = new VkWriteDescriptorSet {
                SType = VkStructureType.VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET,
                DstSet = set,
                DstBinding = binding.Index,
                DescriptorCount = 1,
                DescriptorType = DescriptorType(binding.Kind)
            };
            switch (binding.Kind) {
                case BindingKind.StorageBuffer:
                    buffer.Buffer = device.GetBuffer(value.Buffer.Id).Buffer;
                    buffer.Offset = value.Buffer.First;
                    buffer.Range = value.Buffer.Length;
                    write.BufferInfo = &buffer;
                    break;
                case BindingKind.UniformBuffer:
                    var constants = device.AllocateBuffer((ulong)value.Constants.Length,
                        VkBufferUsageFlags.VK_BUFFER_USAGE_UNIFORM_BUFFER_BIT);
                    _constants.Add(constants);
                    device.UploadCore(constants, 0, value.Constants.Span);
                    buffer.Buffer = constants.Buffer;
                    buffer.Range = (ulong)value.Constants.Length;
                    write.BufferInfo = &buffer;
                    break;
                case BindingKind.Texture2D:
                    image.ImageView = View(commands, value.Texture);
                    image.ImageLayout = VkImageLayout.VK_IMAGE_LAYOUT_GENERAL;
                    write.ImageInfo = &image;
                    break;
                case BindingKind.Sampler:
                    image.Sampler = Sampler(value.Sampler);
                    write.ImageInfo = &image;
                    break;
            }
            Vk.UpdateDescriptorSets(device.Device, [write]);
        }

        private VkSampler Sampler(in SamplerDesc desc)
        {
            static VkSamplerAddressMode Address(AddressMode mode) => mode == AddressMode.Repeat
                ? VkSamplerAddressMode.VK_SAMPLER_ADDRESS_MODE_REPEAT
                : VkSamplerAddressMode.VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_EDGE;
            var filter = desc.Filter == Filter.Linear ? VkFilter.VK_FILTER_LINEAR : VkFilter.VK_FILTER_NEAREST;
            var sampler = Vk.CreateSampler(device.Device, new VkSamplerCreateInfo {
                SType = VkStructureType.VK_STRUCTURE_TYPE_SAMPLER_CREATE_INFO,
                MagFilter = filter,
                MinFilter = filter,
                MipmapMode = desc.Filter == Filter.Linear ? VkSamplerMipmapMode.VK_SAMPLER_MIPMAP_MODE_LINEAR
                    : VkSamplerMipmapMode.VK_SAMPLER_MIPMAP_MODE_NEAREST,
                AddressModeU = Address(desc.U),
                AddressModeV = Address(desc.V),
                AddressModeW = VkSamplerAddressMode.VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_EDGE,
                MaxLod = 1000
            });
            _samplers.Add(sampler);
            return sampler;
        }

        private VkImageView View(VkCommandBuffer commands, TextureView<TextureId> view)
        {
            var texture = device.GetTexture(view.Id);
            var range = new VkImageSubresourceRange {
                AspectMask = view.Range.Aspect == Aspect.Color ? VkImageAspectFlags.VK_IMAGE_ASPECT_COLOR_BIT
                    : VkImageAspectFlags.VK_IMAGE_ASPECT_DEPTH_BIT,
                BaseMipLevel = view.Range.FirstMip,
                LevelCount = view.Range.MipCount,
                BaseArrayLayer = view.Range.FirstLayer,
                LayerCount = view.Range.LayerCount
            };
            var handle = Vk.CreateImageView(device.Device, new VkImageViewCreateInfo {
                SType = VkStructureType.VK_STRUCTURE_TYPE_IMAGE_VIEW_CREATE_INFO,
                Image = texture.Image,
                Format = texture.Format,
                ViewType = VkImageViewType.VK_IMAGE_VIEW_TYPE_2D,
                SubresourceRange = range
            });
            _views.Add(handle);

            // Transition the whole image once. Aborting a command buffer must not publish the transition.
            if (!device._initializedImages.Contains(texture.Image) && device._pendingImages.Add(texture.Image)) {
                var desc = device.GetTextureDesc(view.Id);
                var barrier = new VkImageMemoryBarrier {
                    SType = VkStructureType.VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER,
                    OldLayout = VkImageLayout.VK_IMAGE_LAYOUT_UNDEFINED,
                    NewLayout = VkImageLayout.VK_IMAGE_LAYOUT_GENERAL,
                    SrcQueueFamilyIndex = uint.MaxValue,
                    DstQueueFamilyIndex = uint.MaxValue,
                    DstAccessMask = VkAccessFlags.VK_ACCESS_MEMORY_READ_BIT | VkAccessFlags.VK_ACCESS_MEMORY_WRITE_BIT,
                    Image = texture.Image,
                    SubresourceRange = new() {
                        AspectMask = range.AspectMask, LevelCount = desc.Mips, LayerCount = desc.Layers
                    }
                };
                Vk.PipelineBarrier(commands, VkPipelineStageFlags.VK_PIPELINE_STAGE_TOP_OF_PIPE_BIT,
                    VkPipelineStageFlags.VK_PIPELINE_STAGE_ALL_COMMANDS_BIT, images: [barrier]);
            }
            return handle;
        }

        public void BeginRenderPass(VkCommandBuffer commands, in RenderTarget target)
        {
            var desc = device.GetTextureDesc(target.Color.Id);
            var mip = checked((int)target.Color.Range.FirstMip);
            var width = Math.Max(1u, desc.Width >> mip);
            var height = Math.Max(1u, desc.Height >> mip);
            if (width > device._limits.MaxFramebufferWidth || height > device._limits.MaxFramebufferHeight)
                throw new NotSupportedException("The selected render target exceeds the Vulkan framebuffer limits.");
            var view = View(commands, target.Color);
            _pass = device.CreateRenderPass(ImageFormat(desc.Format), target.Load, target.Store);
            _framebuffer = Vk.CreateFramebuffer(device.Device, new VkFramebufferCreateInfo {
                SType = VkStructureType.VK_STRUCTURE_TYPE_FRAMEBUFFER_CREATE_INFO,
                RenderPass = _pass,
                AttachmentCount = 1,
                Attachments = &view,
                Width = width,
                Height = height,
                Layers = 1
            });
            var area = new VkRect2D { Extent = new() { Width = width, Height = height } };
            var clear = new VkClearValue();
            clear.Color.Float32[0] = target.ClearColor.X;
            clear.Color.Float32[1] = target.ClearColor.Y;
            clear.Color.Float32[2] = target.ClearColor.Z;
            clear.Color.Float32[3] = target.ClearColor.W;
            Vk.BeginRenderPass(commands, new VkRenderPassBeginInfo {
                SType = VkStructureType.VK_STRUCTURE_TYPE_RENDER_PASS_BEGIN_INFO,
                RenderPass = _pass,
                Framebuffer = _framebuffer,
                RenderArea = area,
                ClearValueCount = 1,
                ClearValues = &clear
            });
            Vk.SetViewport(commands, new VkViewport { Width = width, Height = height, MaxDepth = 1 });
            Vk.SetScissor(commands, area);
        }

        public void Dispose()
        {
            if (_framebuffer != default) Vk.DestroyFramebuffer(device.Device, _framebuffer);
            if (_pass != default) Vk.DestroyRenderPass(device.Device, _pass);
            if (_pool != default) Vk.DestroyDescriptorPool(device.Device, _pool);
            foreach (var view in _views) Vk.DestroyImageView(device.Device, view);
            foreach (var sampler in _samplers) Vk.DestroySampler(device.Device, sampler);
            foreach (var buffer in _constants) device.DestroyBufferCore(buffer);
        }
    }
}
