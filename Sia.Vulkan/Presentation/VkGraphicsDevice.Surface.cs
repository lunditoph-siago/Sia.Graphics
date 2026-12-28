using Sia.Graphics;

namespace Sia.Vulkan;

public sealed partial class VkGraphicsDevice
{
    /// <summary>Select one graphics, compute and presentation queue for this window system.</summary>
    public static (VkGraphicsDevice Device, ISurface Surface) CreateForSurface(SurfaceSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        try {
            var device = Create(source, out var surface);
            return (device, surface!);
        }
        catch (VulkanException ex) when (TranslateLoss(ex) is { } loss) {
            throw loss;
        }
    }

    /// <summary>Open another surface of the same kind on a presentation-enabled device.</summary>
    public ISurface CreateSurface(SurfaceSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        CheckIdle();
        if (IsLost) throw new DeviceLostException("The Vulkan device was lost.");
        if (_surfaceKind != source.GetType())
            throw new NotSupportedException("Create the device with CreateForSurface for this window system.");

        VkSurfaceKHR surface = default;
        try {
            surface = CreateSurfaceHandle(_instance, source);
            if (!CanPresent(PhysicalDevice, _family, surface))
                throw new NotSupportedException("The selected Vulkan queue cannot present to this surface.");
            var result = AttachSurface(new VulkanSurface(this, surface));
            surface = default;
            return result;
        }
        catch (VulkanException ex) when (TranslateLoss(ex) is { } loss) {
            if (loss is DeviceLostException) throw LoseDevice(ex);
            throw loss;
        }
        finally {
            if (surface != default) Vk.DestroySurface(_instance, surface);
        }
    }

    private static Exception? TranslateLoss(VulkanException error) => error.Result switch {
        VkResult.VK_ERROR_SURFACE_LOST_KHR => new SurfaceLostException(error.Message, error),
        VkResult.VK_ERROR_DEVICE_LOST => new DeviceLostException(error.Message, error),
        _ => null
    };

    private static unsafe VkInstance CreateInstance(SurfaceSource? source)
    {
        var platform = source switch {
            null => default,
#if VK_USE_PLATFORM_WIN32_KHR
            SurfaceSource.Win32 when OperatingSystem.IsWindows() => "VK_KHR_win32_surface"u8,
#endif
            SurfaceSource.Xlib when OperatingSystem.IsLinux() => "VK_KHR_xlib_surface"u8,
            SurfaceSource.Wayland when OperatingSystem.IsLinux() => "VK_KHR_wayland_surface"u8,
            _ => throw new PlatformNotSupportedException("Unsupported Vulkan window system.")
        };
        var app = new VkApplicationInfo {
            SType = VkStructureType.VK_STRUCTURE_TYPE_APPLICATION_INFO,
            ApiVersion = Math.Min(Vk.EnumerateInstanceVersion(), 1u << 22 | 3u << 12)
        };
        var info = new VkInstanceCreateInfo {
            SType = VkStructureType.VK_STRUCTURE_TYPE_INSTANCE_CREATE_INFO,
            ApplicationInfo = &app
        };
        if (source == null) return Vk.CreateInstance(in info);

        var extensions = Enumerate<VkExtensionProperties>(Vk.EnumerateInstanceExtensionProperties);
        if (!HasExtension(extensions, "VK_KHR_surface"u8) || !HasExtension(extensions, platform))
            throw new NotSupportedException("The Vulkan loader does not support this window system.");
        fixed (byte* surface = "VK_KHR_surface"u8)
        fixed (byte* window = platform) {
            var names = stackalloc byte*[] { surface, window };
            info.EnabledExtensionCount = 2;
            info.EnabledExtensionNames = names;
            return Vk.CreateInstance(in info);
        }
    }

    private static VkSurfaceKHR CreateSurfaceHandle(VkInstance instance, SurfaceSource source) => source switch {
#if VK_USE_PLATFORM_WIN32_KHR
        SurfaceSource.Win32(var module, var window) when module != 0 && window != 0 =>
            Vk.CreateWin32Surface(instance, module, window),
#endif
        SurfaceSource.Xlib(var display, var window) when display != 0 && window != 0 =>
            Vk.CreateXlibSurface(instance, display, window),
        SurfaceSource.Wayland(var display, var window) when display != 0 && window != 0 =>
            Vk.CreateWaylandSurface(instance, display, window),
        _ => throw new ArgumentException("Expected valid native window and display handles.", nameof(source))
    };

    private static bool HasSwapchain(VkPhysicalDevice physical)
        => HasExtension(Enumerate<VkExtensionProperties>((Span<VkExtensionProperties> items, out uint count) =>
            Vk.EnumerateDeviceExtensionProperties(physical, items, out count)), "VK_KHR_swapchain"u8);

    private static bool HasExtension(ReadOnlySpan<VkExtensionProperties> extensions, ReadOnlySpan<byte> name)
    {
        foreach (ref readonly var extension in extensions) {
            ReadOnlySpan<byte> value = extension.ExtensionName;
            if (value[name.Length] == 0 && value.StartsWith(name)) return true;
        }
        return false;
    }

    private delegate VkResult Enumeration<T>(scoped Span<T> values, out uint count);

    private static T[] Enumerate<T>(Enumeration<T> query)
    {
        while (true) {
            Vk.Check(query([], out var count));
            if (count == 0) return [];
            var items = new T[checked((int)count)];
            var result = query(items, out var written);
            if (result == VkResult.VK_INCOMPLETE) continue;
            Vk.Check(result);
            if (written != count) Array.Resize(ref items, checked((int)written));
            return items;
        }
    }

    private static bool CanPresent(VkPhysicalDevice physical, uint family, VkSurfaceKHR surface)
    {
        if (!Vk.GetSurfaceSupport(physical, family, surface)) return false;
        var caps = VulkanSurface.Query(physical, surface, out _);
        return !caps.Formats.IsEmpty && !caps.PresentModes.IsEmpty && caps.Usages.HasFlag(TextureUsage.Attachment);
    }

    private sealed class VulkanSurface(VkGraphicsDevice device, VkSurfaceKHR surface) : Surface(device)
    {
        private static readonly Format[] s_Formats = [Format.Bgra8Unorm, Format.Rgba8Unorm, Format.Rgba16Float];
        private static readonly PresentMode[] s_Modes = [PresentMode.Fifo, PresentMode.Mailbox, PresentMode.Immediate];

        public VkSurfaceKHR Handle => surface;
        public bool Lost { get; set; }

        protected override SurfaceCapabilities QueryCapabilitiesCore()
        {
            if (Lost) throw new SurfaceLostException("The Vulkan surface was lost.");
            try {
                return Query(device.PhysicalDevice, surface, out _);
            }
            catch (VulkanException ex) when (TranslateLoss(ex) is { } loss) {
                if (loss is DeviceLostException) throw device.LoseDevice(ex);
                Lost = true;
                throw loss;
            }
        }

        public static SurfaceCapabilities Query(VkPhysicalDevice physical, VkSurfaceKHR handle, out VkSurfaceCapabilitiesKHR caps)
        {
            caps = Vk.GetSurfaceCapabilities(physical, handle);
            var formats = Enumerate<VkSurfaceFormatKHR>((Span<VkSurfaceFormatKHR> items, out uint count) =>
                Vk.GetSurfaceFormats(physical, handle, items, out count));
            var modes = Enumerate<VkPresentModeKHR>((Span<VkPresentModeKHR> items, out uint count) =>
                Vk.GetSurfacePresentModes(physical, handle, items, out count));
            var colors = s_Formats.Where(format => formats.Any(candidate =>
                candidate.ColorSpace == VkColorSpaceKHR.VK_COLOR_SPACE_SRGB_NONLINEAR_KHR &&
                (candidate.Format == VkFormat.VK_FORMAT_UNDEFINED || candidate.Format == ImageFormat(format))));
            var supported = caps.SupportedUsageFlags;
            var usage = TextureUsage.None;
            if (supported.HasFlag(VkImageUsageFlags.VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT)) usage |= TextureUsage.Attachment;
            if (supported.HasFlag(VkImageUsageFlags.VK_IMAGE_USAGE_SAMPLED_BIT)) usage |= TextureUsage.Sampled;
            if (supported.HasFlag(VkImageUsageFlags.VK_IMAGE_USAGE_TRANSFER_SRC_BIT)) usage |= TextureUsage.CopySrc;
            if (supported.HasFlag(VkImageUsageFlags.VK_IMAGE_USAGE_TRANSFER_DST_BIT)) usage |= TextureUsage.CopyDst;
            return new(colors.ToArray(), s_Modes.Where(mode => modes.Contains(NativeMode(mode))).ToArray(), usage,
                new(caps.MinImageExtent.Width, caps.MinImageExtent.Height),
                new(caps.MaxImageExtent.Width, caps.MaxImageExtent.Height));
        }

        protected override SwapChainBase CreateSwapChainCore(Format format, PresentMode mode, TextureUsage usage)
            => new VulkanSwapChain(device, this, format, mode, usage);

        protected override void DisposeCore() => Vk.DestroySurface(device._instance, surface);
    }

    private static VkPresentModeKHR NativeMode(PresentMode mode) => mode switch {
        PresentMode.Fifo => VkPresentModeKHR.VK_PRESENT_MODE_FIFO_KHR,
        PresentMode.Immediate => VkPresentModeKHR.VK_PRESENT_MODE_IMMEDIATE_KHR,
        PresentMode.Mailbox => VkPresentModeKHR.VK_PRESENT_MODE_MAILBOX_KHR,
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };
}
