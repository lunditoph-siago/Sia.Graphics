using Sia.Graphics;

namespace Sia.Vulkan;

public sealed partial class VkGraphicsDevice
{
    private sealed class VulkanSwapChain(VkGraphicsDevice device, VulkanSurface surface,
        Format format, PresentMode mode, TextureUsage usage) : SwapChainBase(surface, format, mode, usage)
    {
        private readonly record struct Configuration(PixelSize Size, uint Count,
            VkSurfaceTransformFlagBitsKHR Transform, VkCompositeAlphaFlagBitsKHR Alpha);

        private enum Refresh { None, Check, Rebuild }

        private VkSwapchainKHR _chain;
        private VkImage[] _images = [];
        private VkSemaphore[] _finished = [];
        private bool[] _presented = [];
        private uint _index;
        private PixelSize _requested;
        private Configuration _configuration;
        private Refresh _refresh;
        private bool _acquired;
        private bool _outOfDate;
        private bool _queuePending;

        // Only one image is borrowed at a time. The submission fence retires the acquire wait,
        // but only reacquiring a particular image retires the presentation wait for that image.
        private VkSemaphore _available;

        public unsafe void Submit(VkCommandBuffer commands = default, VkFence fence = default)
        {
            var render = commands != default;
            var wait = _available;
            var signal = render ? _finished[_index] : default;
            var stages = VkPipelineStageFlags.VK_PIPELINE_STAGE_ALL_COMMANDS_BIT;
            var submit = new VkSubmitInfo {
                SType = VkStructureType.VK_STRUCTURE_TYPE_SUBMIT_INFO,
                WaitSemaphoreCount = 1,
                WaitSemaphores = &wait,
                WaitDstStageMask = &stages,
                CommandBufferCount = render ? 1u : 0u,
                CommandBuffers = &commands,
                SignalSemaphoreCount = render ? 1u : 0u,
                SignalSemaphores = &signal
            };
            Vk.Submit(device._queue, [submit], fence);
            _acquired = false;
            if (!render) _queuePending = true;
        }

        protected override FrameStatus AcquireCore(PixelSize size, out VkTextureAllocation texture, out PixelSize actual)
        {
            texture = default;
            actual = default;
            if (surface.Lost) return FrameStatus.SurfaceLost;
            try {
                if (_chain == default || _requested != size || _refresh != Refresh.None) {
                    var status = Configure(size);
                    if (status != FrameStatus.Success) return status;
                }

                // An unsubmitted frame may be handed back using a fresh logical generation.
                // Its acquire semaphore has not been consumed and the layout has not changed.
                if (!_acquired) {
                    var result = Vk.AcquireNextImage(device.Device, _chain, 0, _available, default, out var index);
                    if (result is VkResult.VK_NOT_READY or VkResult.VK_TIMEOUT) return FrameStatus.Skipped;
                    if (result == VkResult.VK_SUBOPTIMAL_KHR) _refresh = Refresh.Check;
                    else Vk.Check(result);
                    _index = index;
                    _acquired = true;
                }
                texture = new(_images[_index], default, ImageFormat(Format));
                actual = _configuration.Size;
                return FrameStatus.Success;
            }
            catch (VulkanException ex) {
                return Failure(ex);
            }
        }

        protected override void BeginRenderCore(VkCommandBuffer commands)
        {
            device._pendingImages.Add(_images[_index]);
            Transition(commands, _presented[_index] ? VkImageLayout.VK_IMAGE_LAYOUT_PRESENT_SRC_KHR
                : VkImageLayout.VK_IMAGE_LAYOUT_UNDEFINED, VkImageLayout.VK_IMAGE_LAYOUT_GENERAL);
        }

        protected override void BeforeSubmitCore(VkCommandBuffer commands)
        {
            Transition(commands, VkImageLayout.VK_IMAGE_LAYOUT_GENERAL, VkImageLayout.VK_IMAGE_LAYOUT_PRESENT_SRC_KHR);
            device._pendingImages.Remove(_images[_index]);
            device._pendingFrame = this;
        }

        private void Transition(VkCommandBuffer commands, VkImageLayout from, VkImageLayout to)
        {
            const VkAccessFlags access = VkAccessFlags.VK_ACCESS_MEMORY_READ_BIT | VkAccessFlags.VK_ACCESS_MEMORY_WRITE_BIT;
            var barrier = new VkImageMemoryBarrier {
                SType = VkStructureType.VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER,
                OldLayout = from,
                NewLayout = to,
                SrcAccessMask = from == VkImageLayout.VK_IMAGE_LAYOUT_GENERAL ? access : 0,
                DstAccessMask = to == VkImageLayout.VK_IMAGE_LAYOUT_GENERAL ? access : 0,
                SrcQueueFamilyIndex = uint.MaxValue,
                DstQueueFamilyIndex = uint.MaxValue,
                Image = _images[_index],
                SubresourceRange = new() {
                    AspectMask = VkImageAspectFlags.VK_IMAGE_ASPECT_COLOR_BIT,
                    LevelCount = 1,
                    LayerCount = 1
                }
            };
            Vk.PipelineBarrier(commands, VkPipelineStageFlags.VK_PIPELINE_STAGE_ALL_COMMANDS_BIT,
                VkPipelineStageFlags.VK_PIPELINE_STAGE_ALL_COMMANDS_BIT, images: [barrier]);
        }

        protected override FrameStatus PresentCore()
        {
            _queuePending = true;
            var result = Vk.Present(device._queue, _chain, _index, [_finished[_index]]);
            if (result == VkResult.VK_SUBOPTIMAL_KHR) _refresh = Refresh.Check;
            else if (result != VkResult.VK_SUCCESS) return Failure(new VulkanException(result, nameof(Vk.Present)));
            _presented[_index] = true;
            _outOfDate = false;
            return FrameStatus.Success;
        }

        private FrameStatus Failure(VulkanException error)
        {
            _refresh = Refresh.Rebuild;
            switch (error.Result) {
                case VkResult.VK_ERROR_OUT_OF_DATE_KHR:
                    // Retry one native rebuild before asking the host to renegotiate.
                    if (_outOfDate) return FrameStatus.RecreateSwapChain;
                    _outOfDate = true;
                    return FrameStatus.Skipped;
                case VkResult.VK_ERROR_SURFACE_LOST_KHR:
                    surface.Lost = true;
                    return FrameStatus.SurfaceLost;
                case VkResult.VK_ERROR_DEVICE_LOST:
                    device._lost = true;
                    return FrameStatus.DeviceLost;
                default:
                    throw error;
            }
        }

        protected override void ReleaseCore(FrameDisposition disposition)
        {
            // After submission the finished semaphore cannot be signaled again without a wait.
            // Retire this swap chain instead of displaying a frame the caller discarded.
            if (disposition != FrameDisposition.Presented && !_acquired) _refresh = Refresh.Rebuild;
        }

        private FrameStatus Configure(PixelSize size)
        {
            var caps = VulkanSurface.Query(device.PhysicalDevice, surface.Handle, out var native);
            if (!caps.Formats.Span.Contains(Format) || !caps.PresentModes.Span.Contains(PresentMode)
                || (Usage & ~caps.Usages) != 0)
                return FrameStatus.RecreateSwapChain;

            var extent = native.CurrentExtent;
            if (extent.Width == uint.MaxValue) {
                if (caps.MaxSize.IsEmpty) return FrameStatus.Skipped;
                extent.Width = Math.Clamp(size.Width, caps.MinSize.Width, caps.MaxSize.Width);
                extent.Height = Math.Clamp(size.Height, caps.MinSize.Height, caps.MaxSize.Height);
            }
            if (extent.Width == 0 || extent.Height == 0) return FrameStatus.Skipped;
            var count = native.MinImageCount;
            if (native.MaxImageCount == 0 || count < native.MaxImageCount) count++;
            var alpha = (uint)native.SupportedCompositeAlpha;
            if (alpha == 0) throw new NotSupportedException("No Vulkan composite alpha mode is available.");
            var configuration = new Configuration(new(extent.Width, extent.Height), count, native.CurrentTransform,
                (VkCompositeAlphaFlagBitsKHR)(alpha & (~alpha + 1)));
            // SUBOPTIMAL still presents successfully. A driver may report it every frame
            // even when rebuilding would produce exactly the same swap chain.
            if (_refresh != Refresh.Rebuild && _chain != default && configuration == _configuration) {
                _requested = size;
                _refresh = Refresh.None;
                return FrameStatus.Success;
            }

            var info = new VkSwapchainCreateInfoKHR {
                SType = VkStructureType.VK_STRUCTURE_TYPE_SWAPCHAIN_CREATE_INFO_KHR,
                Surface = surface.Handle,
                MinImageCount = count,
                ImageFormat = ImageFormat(Format),
                ImageColorSpace = VkColorSpaceKHR.VK_COLOR_SPACE_SRGB_NONLINEAR_KHR,
                ImageExtent = extent,
                ImageArrayLayers = 1,
                ImageUsage = ImageUsage(Format, Usage),
                ImageSharingMode = VkSharingMode.VK_SHARING_MODE_EXCLUSIVE,
                PreTransform = native.CurrentTransform,
                CompositeAlpha = configuration.Alpha,
                PresentMode = NativeMode(PresentMode),
                Clipped = 1
            };

            Destroy();
            if (device.IsLost) return FrameStatus.DeviceLost;
            _chain = Vk.CreateSwapchain(device.Device, in info);
            try {
                _images = Enumerate<VkImage>((Span<VkImage> images, out uint written) =>
                    Vk.GetSwapchainImages(device.Device, _chain, images, out written));
                if (_images.Length == 0) throw new InvalidOperationException("The swap chain contains no images.");
                _presented = new bool[_images.Length];
                _finished = new VkSemaphore[_images.Length];
                _available = Vk.CreateSemaphore(device.Device);
                for (var i = 0; i < _images.Length; ++i)
                    _finished[i] = Vk.CreateSemaphore(device.Device);
                _requested = size;
                _configuration = configuration;
                _refresh = Refresh.None;
                return FrameStatus.Success;
            }
            catch {
                Destroy();
                throw;
            }
        }

        private void Destroy()
        {
            if (_chain == default) return;
            _refresh = Refresh.Rebuild;
            if (!device.IsLost) {
                try {
                    // A discarded acquisition still needs a wait. Drain it together
                    // with prior presents, keeping all handles intact if the wait fails.
                    if (_acquired) Submit();
                    if (_queuePending) Vk.WaitIdle(device._queue);
                }
                catch (VulkanException ex) when (ex.Result == VkResult.VK_ERROR_DEVICE_LOST) {
                    device._lost = true;
                }
            }

            foreach (var semaphore in _finished)
                if (semaphore != default) Vk.DestroySemaphore(device.Device, semaphore);
            if (_available != default) Vk.DestroySemaphore(device.Device, _available);
            Vk.DestroySwapchain(device.Device, _chain);
            _available = default;
            _chain = default;
            _images = [];
            _presented = [];
            _finished = [];
            _acquired = _queuePending = false;
        }

        protected override ValueTask DisposeCoreAsync()
        {
            Destroy();
            return ValueTask.CompletedTask;
        }
    }
}
