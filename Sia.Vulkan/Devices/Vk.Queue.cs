namespace Sia.Vulkan;

public static unsafe partial class Vk
{
    public static VkQueue GetDeviceQueue(VkDevice device, uint queueFamilyIndex, uint queueIndex = 0)
    {
        VkQueue queue;
        VkUnsafe.vkGetDeviceQueue(device, queueFamilyIndex, queueIndex, &queue);
        return queue;
    }

    public static void Submit(VkQueue queue, VkCommandBuffer commands, VkFence fence = default)
    {
        var submit = new VkSubmitInfo {
            SType = VkStructureType.VK_STRUCTURE_TYPE_SUBMIT_INFO,
            CommandBufferCount = 1,
            CommandBuffers = &commands
        };
        Check(VkUnsafe.vkQueueSubmit(queue, 1, &submit, fence));
    }

    public static void Submit(VkQueue queue, scoped ReadOnlySpan<VkSubmitInfo> submits, VkFence fence = default)
    {
        fixed (VkSubmitInfo* data = submits) {
            Check(VkUnsafe.vkQueueSubmit(queue, (uint)submits.Length, data, fence));
        }
    }

    public static void WaitIdle(VkQueue queue)
        => Check(VkUnsafe.vkQueueWaitIdle(queue));
}
