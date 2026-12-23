namespace Sia.Vulkan;

public static unsafe partial class Vk
{
    public static VkResult EnumeratePhysicalDevices(
        VkInstance instance, scoped Span<VkPhysicalDevice> devices, out uint count)
    {
        var length = (uint)devices.Length;
        fixed (VkPhysicalDevice* data = devices) {
            var result = VkUnsafe.vkEnumeratePhysicalDevices(instance, &length, data);
            count = length;
            return result;
        }
    }

    public static VkPhysicalDevice[] EnumeratePhysicalDevices(VkInstance instance)
    {
        while (true) {
            Check(EnumeratePhysicalDevices(instance, [], out var count));
            if (count == 0) return [];

            var devices = new VkPhysicalDevice[checked((int)count)];
            var result = EnumeratePhysicalDevices(instance, devices, out var written);
            if (result == VkResult.VK_INCOMPLETE) continue;
            Check(result);
            if (written != count) Array.Resize(ref devices, checked((int)written));
            return devices;
        }
    }

    public static VkResult EnumerateDeviceExtensionProperties(
        VkPhysicalDevice physicalDevice, scoped Span<VkExtensionProperties> properties, out uint count)
    {
        var length = (uint)properties.Length;
        fixed (VkExtensionProperties* data = properties) {
            var result = VkUnsafe.vkEnumerateDeviceExtensionProperties(physicalDevice, null, &length, data);
            count = length;
            return result;
        }
    }

    public static VkPhysicalDeviceProperties GetPhysicalDeviceProperties(VkPhysicalDevice physicalDevice)
    {
        VkPhysicalDeviceProperties properties;
        VkUnsafe.vkGetPhysicalDeviceProperties(physicalDevice, &properties);
        return properties;
    }

    public static VkPhysicalDeviceFeatures GetPhysicalDeviceFeatures(VkPhysicalDevice physicalDevice)
    {
        VkPhysicalDeviceFeatures features;
        VkUnsafe.vkGetPhysicalDeviceFeatures(physicalDevice, &features);
        return features;
    }

    public static VkPhysicalDeviceMemoryProperties GetPhysicalDeviceMemoryProperties(VkPhysicalDevice physicalDevice)
    {
        VkPhysicalDeviceMemoryProperties properties;
        VkUnsafe.vkGetPhysicalDeviceMemoryProperties(physicalDevice, &properties);
        return properties;
    }

    public static VkResult GetPhysicalDeviceImageFormatProperties(
        VkPhysicalDevice physicalDevice, in VkImageCreateInfo info, out VkImageFormatProperties properties)
    {
        fixed (VkImageFormatProperties* output = &properties) {
            return VkUnsafe.vkGetPhysicalDeviceImageFormatProperties(physicalDevice, info.Format, info.ImageType,
                info.Tiling, info.Usage, info.Flags, output);
        }
    }

    public static VkQueueFamilyProperties[] GetQueueFamilyProperties(VkPhysicalDevice physicalDevice)
    {
        uint count;
        VkUnsafe.vkGetPhysicalDeviceQueueFamilyProperties(physicalDevice, &count, null);
        var families = new VkQueueFamilyProperties[checked((int)count)];
        fixed (VkQueueFamilyProperties* data = families) {
            VkUnsafe.vkGetPhysicalDeviceQueueFamilyProperties(physicalDevice, &count, data);
        }
        if (count != families.Length) Array.Resize(ref families, checked((int)count));
        return families;
    }
}
