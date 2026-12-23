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

    public static VkSurfaceKHR CreateXlibSurface(VkInstance instance, nint display, ulong window)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        var create = VkUnsafe.GetCreateXlibSurfaceKHR(instance);
        if (create == null) throw new NotSupportedException("VK_KHR_xlib_surface is unavailable.");
        var info = new VkXlibSurfaceCreateInfoKHR {
            SType = VkStructureType.VK_STRUCTURE_TYPE_XLIB_SURFACE_CREATE_INFO_KHR,
            Dpy = display,
            Window = checked((nuint)window)
        };
        VkSurfaceKHR surface;
        Check(create(instance, &info, null, &surface));
        return surface;
    }

    public static VkSurfaceKHR CreateWaylandSurface(VkInstance instance, nint display, nint window)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        var create = VkUnsafe.GetCreateWaylandSurfaceKHR(instance);
        if (create == null) throw new NotSupportedException("VK_KHR_wayland_surface is unavailable.");
        var info = new VkWaylandSurfaceCreateInfoKHR {
            SType = VkStructureType.VK_STRUCTURE_TYPE_WAYLAND_SURFACE_CREATE_INFO_KHR,
            Display = display,
            Surface = window
        };
        VkSurfaceKHR surface;
        Check(create(instance, &info, null, &surface));
        return surface;
    }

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
