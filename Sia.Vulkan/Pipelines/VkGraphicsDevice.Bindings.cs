using Sia.Graphics;
using Sia.Shader.Artifacts;
using Sia.Shader.Layout;

namespace Sia.Vulkan;

public sealed partial class VkGraphicsDevice
{
    // The logical texture generation changes on each acquisition. Native views
    // live with the actual image, including images owned by a swap chain.
    private sealed unsafe class Bindings(VkGraphicsDevice device) : IDisposable
    {
        private readonly Dictionary<VkImage, ImageBindings> _images = [];
        private readonly Dictionary<SamplerDesc, VkSampler> _samplers = [];
        private readonly Dictionary<(VkFormat, LoadOp, StoreOp), VkRenderPass> _passes = [];

        private sealed class ImageBindings
        {
            public readonly Dictionary<Subresources, VkImageView> Views = [];
            public readonly Dictionary<(VkImageView, VkRenderPass), VkFramebuffer> Framebuffers = [];
        }

        public void Write(VkCommandBuffer commands, ReadOnlySpan<VkDescriptorSet> sets,
            ReadOnlySpan<PhysicalBinding> bindings, ReadOnlySpan<BoundResource> resources)
        {
            // Batch native updates while bounding stack usage independently of device limits.
            var capacity = Math.Min(32, resources.Length);
            var buffers = stackalloc VkDescriptorBufferInfo[capacity];
            var images = stackalloc VkDescriptorImageInfo[capacity];
            Span<VkWriteDescriptorSet> writes = stackalloc VkWriteDescriptorSet[capacity];
            for (var first = 0; first < resources.Length; first += capacity) {
                var count = Math.Min(capacity, resources.Length - first);
                for (var i = 0; i < count; i++) {
                    ref readonly var value = ref resources[first + i];
                    ref readonly var binding = ref bindings[first + i];
                    var write = new VkWriteDescriptorSet {
                        SType = VkStructureType.VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET,
                        DstSet = sets[(int)binding.Group],
                        DstBinding = binding.Index,
                        DescriptorCount = 1,
                        DescriptorType = DescriptorType(binding.Kind)
                    };
                    switch (binding.Kind) {
                        case BindingKind.StorageBuffer:
                            buffers[i] = new() {
                                Buffer = device.GetBuffer(value.Buffer.Id).Buffer,
                                Offset = value.Buffer.First,
                                Range = value.Buffer.Length
                            };
                            write.BufferInfo = &buffers[i];
                            break;
                        case BindingKind.UniformBuffer:
                            buffers[i] = device.Recording.Stage(value.Constants.Span, Math.Max(4u, device.Limits.UniformAlignment));
                            write.BufferInfo = &buffers[i];
                            break;
                        case BindingKind.Texture2D:
                            images[i] = new() {
                                ImageView = View(commands, value.Texture, out _),
                                ImageLayout = VkImageLayout.VK_IMAGE_LAYOUT_GENERAL
                            };
                            write.ImageInfo = &images[i];
                            break;
                        case BindingKind.Sampler:
                            images[i] = new() { Sampler = Sampler(value.Sampler) };
                            write.ImageInfo = &images[i];
                            break;
                    }
                    writes[i] = write;
                }
                Vk.UpdateDescriptorSets(device.Device, writes[..count]);
            }
        }

        private VkSampler Sampler(in SamplerDesc desc)
        {
            static VkSamplerAddressMode Address(AddressMode mode) => mode == AddressMode.Repeat
                ? VkSamplerAddressMode.VK_SAMPLER_ADDRESS_MODE_REPEAT
                : VkSamplerAddressMode.VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_EDGE;
            if (_samplers.TryGetValue(desc, out var cached)) return cached;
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
            _samplers.Add(desc, sampler);
            return sampler;
        }

        private VkImageView View(VkCommandBuffer commands, TextureView<TextureId> view, out ImageBindings image)
        {
            var texture = device.GetTexture(view.Id);
            // A cached view can outlive an abandoned command buffer and its initial transition.
            if (!device._initializedImages.Contains(texture.Image) && device._pendingImages.Add(texture.Image))
                Initialize(commands, texture.Image, device.GetTextureDesc(view.Id), view.Range.Aspect);
            if (!_images.TryGetValue(texture.Image, out image!))
                _images.Add(texture.Image, image = new());
            if (image.Views.TryGetValue(view.Range, out var cached)) return cached;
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
            image.Views.Add(view.Range, handle);
            return handle;
        }

        private static void Initialize(VkCommandBuffer commands, VkImage image, in TextureDesc desc, Aspect aspect)
        {
            var barrier = new VkImageMemoryBarrier {
                SType = VkStructureType.VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER,
                OldLayout = VkImageLayout.VK_IMAGE_LAYOUT_UNDEFINED,
                NewLayout = VkImageLayout.VK_IMAGE_LAYOUT_GENERAL,
                SrcQueueFamilyIndex = uint.MaxValue,
                DstQueueFamilyIndex = uint.MaxValue,
                DstAccessMask = VkAccessFlags.VK_ACCESS_MEMORY_READ_BIT | VkAccessFlags.VK_ACCESS_MEMORY_WRITE_BIT,
                Image = image,
                SubresourceRange = new() {
                    AspectMask = aspect == Aspect.Color ? VkImageAspectFlags.VK_IMAGE_ASPECT_COLOR_BIT
                        : VkImageAspectFlags.VK_IMAGE_ASPECT_DEPTH_BIT,
                    LevelCount = desc.Mips,
                    LayerCount = desc.Layers
                }
            };
            Vk.PipelineBarrier(commands, VkPipelineStageFlags.VK_PIPELINE_STAGE_TOP_OF_PIPE_BIT,
                VkPipelineStageFlags.VK_PIPELINE_STAGE_ALL_COMMANDS_BIT, images: [barrier]);
        }

        public void BeginRenderPass(VkCommandBuffer commands, in RenderTarget target)
        {
            var desc = device.GetTextureDesc(target.Color.Id);
            var mip = checked((int)target.Color.Range.FirstMip);
            var width = Math.Max(1u, desc.Width >> mip);
            var height = Math.Max(1u, desc.Height >> mip);
            if (width > device._limits.MaxFramebufferWidth || height > device._limits.MaxFramebufferHeight)
                throw new NotSupportedException("The selected render target exceeds the Vulkan framebuffer limits.");
            var view = View(commands, target.Color, out var image);
            var format = ImageFormat(desc.Format);
            var key = (format, target.Load, target.Store);
            if (!_passes.TryGetValue(key, out var pass)) {
                pass = device.CreateRenderPass(format, target.Load, target.Store);
                _passes.Add(key, pass);
            }
            if (!image.Framebuffers.TryGetValue((view, pass), out var framebuffer)) {
                framebuffer = Vk.CreateFramebuffer(device.Device, new VkFramebufferCreateInfo {
                    SType = VkStructureType.VK_STRUCTURE_TYPE_FRAMEBUFFER_CREATE_INFO,
                    RenderPass = pass,
                    AttachmentCount = 1,
                    Attachments = &view,
                    Width = width,
                    Height = height,
                    Layers = 1
                });
                image.Framebuffers.Add((view, pass), framebuffer);
            }
            var area = new VkRect2D { Extent = new() { Width = width, Height = height } };
            var clear = new VkClearValue();
            clear.Color.Float32[0] = target.ClearColor.X;
            clear.Color.Float32[1] = target.ClearColor.Y;
            clear.Color.Float32[2] = target.ClearColor.Z;
            clear.Color.Float32[3] = target.ClearColor.W;
            Vk.BeginRenderPass(commands, new VkRenderPassBeginInfo {
                SType = VkStructureType.VK_STRUCTURE_TYPE_RENDER_PASS_BEGIN_INFO,
                RenderPass = pass,
                Framebuffer = framebuffer,
                RenderArea = area,
                ClearValueCount = 1,
                ClearValues = &clear
            });
            Vk.SetViewport(commands, new VkViewport { Width = width, Height = height, MaxDepth = 1 });
            Vk.SetScissor(commands, area);
        }

        public void ReleaseImage(VkImage handle)
        {
            if (!_images.Remove(handle, out var image)) return;
            foreach (var framebuffer in image.Framebuffers.Values) Vk.DestroyFramebuffer(device.Device, framebuffer);
            foreach (var view in image.Views.Values) Vk.DestroyImageView(device.Device, view);
        }

        public void Dispose()
        {
            foreach (var image in _images.Keys) ReleaseImage(image);
            foreach (var pass in _passes.Values) Vk.DestroyRenderPass(device.Device, pass);
            foreach (var sampler in _samplers.Values) Vk.DestroySampler(device.Device, sampler);
        }
    }
}
