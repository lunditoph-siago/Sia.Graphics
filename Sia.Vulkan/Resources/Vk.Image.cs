namespace Sia.Vulkan;

public static unsafe partial class Vk
{
    public static VkImage CreateImage(VkDevice device, in VkImageCreateInfo info)
    {
        VkImage image;
        fixed (VkImageCreateInfo* ptr = &info) {
            Check(VkUnsafe.vkCreateImage(device, ptr, null, &image));
        }
        return image;
    }

    public static void DestroyImage(VkDevice device, VkImage image)
        => VkUnsafe.vkDestroyImage(device, image, null);

    public static VkMemoryRequirements GetImageMemoryRequirements(VkDevice device, VkImage image)
    {
        VkMemoryRequirements requirements;
        VkUnsafe.vkGetImageMemoryRequirements(device, image, &requirements);
        return requirements;
    }

    public static void BindImageMemory(VkDevice device, VkImage image, VkDeviceMemory memory, ulong offset = 0)
        => Check(VkUnsafe.vkBindImageMemory(device, image, memory, offset));

    public static VkImageView CreateImageView(VkDevice device, in VkImageViewCreateInfo info)
    {
        VkImageView view;
        fixed (VkImageViewCreateInfo* ptr = &info) {
            Check(VkUnsafe.vkCreateImageView(device, ptr, null, &view));
        }
        return view;
    }

    public static void DestroyImageView(VkDevice device, VkImageView view)
        => VkUnsafe.vkDestroyImageView(device, view, null);
}
