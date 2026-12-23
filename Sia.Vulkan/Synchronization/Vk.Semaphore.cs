namespace Sia.Vulkan;

public static unsafe partial class Vk
{
    public static VkSemaphore CreateSemaphore(VkDevice device)
    {
        var info = new VkSemaphoreCreateInfo {
            SType = VkStructureType.VK_STRUCTURE_TYPE_SEMAPHORE_CREATE_INFO
        };
        return CreateSemaphore(device, in info);
    }

    public static VkSemaphore CreateSemaphore(VkDevice device, in VkSemaphoreCreateInfo info)
    {
        VkSemaphore semaphore;
        fixed (VkSemaphoreCreateInfo* ptr = &info) {
            Check(VkUnsafe.vkCreateSemaphore(device, ptr, null, &semaphore));
        }
        return semaphore;
    }

    public static void DestroySemaphore(VkDevice device, VkSemaphore semaphore)
        => VkUnsafe.vkDestroySemaphore(device, semaphore, null);
}
