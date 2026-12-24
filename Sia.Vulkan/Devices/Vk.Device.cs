namespace Sia.Vulkan;

public static unsafe partial class Vk
{
    public static VkDevice CreateDevice(VkPhysicalDevice physicalDevice, uint queueFamilyIndex)
        => CreateDevice(physicalDevice, queueFamilyIndex, default);

    public static VkDevice CreateDevice(VkPhysicalDevice physicalDevice, uint queueFamilyIndex, VkPhysicalDeviceFeatures features)
        => CreateDevice(physicalDevice, queueFamilyIndex, features, false);

    internal static VkDevice CreateDevice(VkPhysicalDevice physicalDevice, uint queueFamilyIndex,
        VkPhysicalDeviceFeatures features, bool swapchain)
    {
        var priority = 1f;
        var queue = new VkDeviceQueueCreateInfo {
            SType = VkStructureType.VK_STRUCTURE_TYPE_DEVICE_QUEUE_CREATE_INFO,
            QueueFamilyIndex = queueFamilyIndex,
            QueueCount = 1,
            QueuePriorities = &priority
        };
        var info = new VkDeviceCreateInfo {
            SType = VkStructureType.VK_STRUCTURE_TYPE_DEVICE_CREATE_INFO,
            QueueCreateInfoCount = 1,
            QueueCreateInfos = &queue,
            EnabledFeatures = &features
        };
        if (!swapchain) return CreateDevice(physicalDevice, in info);
        fixed (byte* extension = "VK_KHR_swapchain"u8) {
            var name = extension;
            info.EnabledExtensionCount = 1;
            info.EnabledExtensionNames = &name;
            return CreateDevice(physicalDevice, in info);
        }
    }

    public static VkDevice CreateDevice(VkPhysicalDevice physicalDevice, in VkDeviceCreateInfo info)
    {
        VkDevice device;
        fixed (VkDeviceCreateInfo* ptr = &info) {
            Check(VkUnsafe.vkCreateDevice(physicalDevice, ptr, null, &device));
        }
        return device;
    }

    public static void WaitIdle(VkDevice device)
        => Check(VkUnsafe.vkDeviceWaitIdle(device));

    public static void DestroyDevice(VkDevice device)
        => VkUnsafe.vkDestroyDevice(device, null);
}
