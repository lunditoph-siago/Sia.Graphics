namespace Sia.Vulkan;

public static unsafe partial class Vk
{
#if VK_USE_PLATFORM_WIN32_KHR
    public static VkSurfaceKHR CreateWin32Surface(VkInstance instance, nint hinstance, nint hwnd)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var info = new VkWin32SurfaceCreateInfoKHR {
            SType = VkStructureType.VK_STRUCTURE_TYPE_WIN32_SURFACE_CREATE_INFO_KHR,
            Hinstance = hinstance,
            Hwnd = hwnd
        };
        VkSurfaceKHR surface;
        Check(VkUnsafe.vkCreateWin32SurfaceKHR(instance, &info, null, &surface));
        return surface;
    }
#endif

    public static void DestroySurface(VkInstance instance, VkSurfaceKHR surface)
        => VkUnsafe.vkDestroySurfaceKHR(instance, surface, null);

    public static bool GetSurfaceSupport(VkPhysicalDevice physicalDevice, uint queueFamilyIndex, VkSurfaceKHR surface)
    {
        uint supported;
        Check(VkUnsafe.vkGetPhysicalDeviceSurfaceSupportKHR(physicalDevice, queueFamilyIndex, surface, &supported));
        return supported != 0;
    }

    public static VkSurfaceCapabilitiesKHR GetSurfaceCapabilities(VkPhysicalDevice physicalDevice, VkSurfaceKHR surface)
    {
        VkSurfaceCapabilitiesKHR capabilities;
        Check(VkUnsafe.vkGetPhysicalDeviceSurfaceCapabilitiesKHR(physicalDevice, surface, &capabilities));
        return capabilities;
    }

    public static VkResult GetSurfaceFormats(
        VkPhysicalDevice physicalDevice, VkSurfaceKHR surface, scoped Span<VkSurfaceFormatKHR> formats, out uint count)
    {
        var length = (uint)formats.Length;
        fixed (VkSurfaceFormatKHR* data = formats) {
            var result = VkUnsafe.vkGetPhysicalDeviceSurfaceFormatsKHR(physicalDevice, surface, &length, data);
            count = length;
            return result;
        }
    }

    public static VkResult GetSurfacePresentModes(
        VkPhysicalDevice physicalDevice, VkSurfaceKHR surface, scoped Span<VkPresentModeKHR> modes, out uint count)
    {
        var length = (uint)modes.Length;
        fixed (VkPresentModeKHR* data = modes) {
            var result = VkUnsafe.vkGetPhysicalDeviceSurfacePresentModesKHR(physicalDevice, surface, &length, data);
            count = length;
            return result;
        }
    }
}
