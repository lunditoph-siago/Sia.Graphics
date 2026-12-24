namespace Sia.Vulkan;

public static unsafe partial class Vk
{
    /// <summary>Enable VK_EXT_debug_utils when creating the instance and keep the callback alive until destruction.</summary>
    public static VkResult CreateDebugUtilsMessenger(
        VkInstance instance, in VkDebugUtilsMessengerCreateInfoEXT info, out VkDebugUtilsMessengerEXT messenger)
    {
        var create = VkUnsafe.GetCreateDebugUtilsMessengerEXT(instance);
        messenger = default;
        if (create == null || VkUnsafe.GetDestroyDebugUtilsMessengerEXT(instance) == null)
            return VkResult.VK_ERROR_EXTENSION_NOT_PRESENT;

        fixed (VkDebugUtilsMessengerCreateInfoEXT* ptr = &info)
        fixed (VkDebugUtilsMessengerEXT* output = &messenger) {
            return create(instance, ptr, null, output);
        }
    }

    public static void DestroyDebugUtilsMessenger(VkInstance instance, VkDebugUtilsMessengerEXT messenger)
    {
        var destroy = VkUnsafe.GetDestroyDebugUtilsMessengerEXT(instance);
        if (destroy == null) throw new EntryPointNotFoundException("vkDestroyDebugUtilsMessengerEXT");
        destroy(instance, messenger, null);
    }

    public static VkResult SetDebugUtilsObjectName(VkDevice device, in VkDebugUtilsObjectNameInfoEXT info)
    {
        var setName = VkUnsafe.GetSetDebugUtilsObjectNameEXT(device);
        if (setName == null) return VkResult.VK_ERROR_EXTENSION_NOT_PRESENT;
        fixed (VkDebugUtilsObjectNameInfoEXT* ptr = &info) {
            return setName(device, ptr);
        }
    }
}
