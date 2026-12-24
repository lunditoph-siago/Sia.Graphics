namespace Sia.Vulkan;

public static unsafe partial class Vk
{
    public static VkSwapchainKHR CreateSwapchain(VkDevice device, in VkSwapchainCreateInfoKHR info)
    {
        VkSwapchainKHR swapchain;
        fixed (VkSwapchainCreateInfoKHR* ptr = &info) {
            Check(VkUnsafe.vkCreateSwapchainKHR(device, ptr, null, &swapchain));
        }
        return swapchain;
    }

    public static void DestroySwapchain(VkDevice device, VkSwapchainKHR swapchain)
        => VkUnsafe.vkDestroySwapchainKHR(device, swapchain, null);

    public static VkResult GetSwapchainImages(
        VkDevice device, VkSwapchainKHR swapchain, scoped Span<VkImage> images, out uint count)
    {
        var length = (uint)images.Length;
        fixed (VkImage* data = images) {
            var result = VkUnsafe.vkGetSwapchainImagesKHR(device, swapchain, &length, data);
            count = length;
            return result;
        }
    }

    /// <summary>Use the returned index only on success or VK_SUBOPTIMAL_KHR.</summary>
    public static VkResult AcquireNextImage(
        VkDevice device, VkSwapchainKHR swapchain, ulong timeout, VkSemaphore semaphore, VkFence fence, out uint imageIndex)
    {
        if (semaphore == default && fence == default)
            throw new ArgumentException("Acquiring an image requires a semaphore or fence.");

        var index = uint.MaxValue;
        var result = VkUnsafe.vkAcquireNextImageKHR(device, swapchain, timeout, semaphore, fence, &index);
        imageIndex = index;
        return result;
    }

    public static VkResult Present(
        VkQueue queue, VkSwapchainKHR swapchain, uint imageIndex, scoped ReadOnlySpan<VkSemaphore> waits = default)
    {
        fixed (VkSemaphore* data = waits) {
            var info = new VkPresentInfoKHR {
                SType = VkStructureType.VK_STRUCTURE_TYPE_PRESENT_INFO_KHR,
                WaitSemaphoreCount = (uint)waits.Length,
                WaitSemaphores = data,
                SwapchainCount = 1,
                Swapchains = &swapchain,
                ImageIndices = &imageIndex
            };
            return Present(queue, in info);
        }
    }

    public static VkResult Present(VkQueue queue, in VkPresentInfoKHR info)
    {
        fixed (VkPresentInfoKHR* ptr = &info) {
            return VkUnsafe.vkQueuePresentKHR(queue, ptr);
        }
    }
}
