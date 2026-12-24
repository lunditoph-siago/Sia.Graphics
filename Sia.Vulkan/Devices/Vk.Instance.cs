namespace Sia.Vulkan;

public static unsafe partial class Vk
{
    public static uint EnumerateInstanceVersion()
    {
        if (!VkUnsafe.HasEnumerateInstanceVersion)
            return 1u << 22; // Vulkan 1.0 loaders do not export vkEnumerateInstanceVersion.

        uint version;
        Check(VkUnsafe.vkEnumerateInstanceVersion(&version));
        return version;
    }

    public static VkResult EnumerateInstanceExtensionProperties(
        scoped Span<VkExtensionProperties> properties, out uint count)
    {
        var length = (uint)properties.Length;
        fixed (VkExtensionProperties* data = properties) {
            var result = VkUnsafe.vkEnumerateInstanceExtensionProperties(null, &length, data);
            count = length;
            return result;
        }
    }

    public static VkResult EnumerateInstanceLayerProperties(
        scoped Span<VkLayerProperties> properties, out uint count)
    {
        var length = (uint)properties.Length;
        fixed (VkLayerProperties* data = properties) {
            var result = VkUnsafe.vkEnumerateInstanceLayerProperties(&length, data);
            count = length;
            return result;
        }
    }

    public static VkInstance CreateInstance()
    {
        var info = new VkInstanceCreateInfo {
            SType = VkStructureType.VK_STRUCTURE_TYPE_INSTANCE_CREATE_INFO
        };
        return CreateInstance(in info);
    }

    public static VkInstance CreateInstance(in VkInstanceCreateInfo info)
    {
        VkInstance instance;
        fixed (VkInstanceCreateInfo* ptr = &info) {
            Check(VkUnsafe.vkCreateInstance(ptr, null, &instance));
        }
        return instance;
    }

    public static void DestroyInstance(VkInstance instance)
        => VkUnsafe.vkDestroyInstance(instance, null);
}
