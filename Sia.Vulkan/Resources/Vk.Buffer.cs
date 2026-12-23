namespace Sia.Vulkan;

public static unsafe partial class Vk
{
    public static VkBuffer CreateBuffer(VkDevice device, ulong size, VkBufferUsageFlags usage)
    {
        ArgumentOutOfRangeException.ThrowIfZero(size);
        var info = new VkBufferCreateInfo {
            SType = VkStructureType.VK_STRUCTURE_TYPE_BUFFER_CREATE_INFO,
            Size = size,
            Usage = usage,
            SharingMode = VkSharingMode.VK_SHARING_MODE_EXCLUSIVE
        };
        return CreateBuffer(device, in info);
    }

    public static VkBuffer CreateBuffer(VkDevice device, in VkBufferCreateInfo info)
    {
        VkBuffer buffer;
        fixed (VkBufferCreateInfo* ptr = &info) {
            Check(VkUnsafe.vkCreateBuffer(device, ptr, null, &buffer));
        }
        return buffer;
    }

    public static void DestroyBuffer(VkDevice device, VkBuffer buffer)
        => VkUnsafe.vkDestroyBuffer(device, buffer, null);

    public static VkMemoryRequirements GetBufferMemoryRequirements(VkDevice device, VkBuffer buffer)
    {
        VkMemoryRequirements requirements;
        VkUnsafe.vkGetBufferMemoryRequirements(device, buffer, &requirements);
        return requirements;
    }

    public static void BindBufferMemory(VkDevice device, VkBuffer buffer, VkDeviceMemory memory, ulong offset = 0)
        => Check(VkUnsafe.vkBindBufferMemory(device, buffer, memory, offset));

    public static VkBufferView CreateBufferView(VkDevice device, in VkBufferViewCreateInfo info)
    {
        VkBufferView view;
        fixed (VkBufferViewCreateInfo* ptr = &info) {
            Check(VkUnsafe.vkCreateBufferView(device, ptr, null, &view));
        }
        return view;
    }

    public static void DestroyBufferView(VkDevice device, VkBufferView view)
        => VkUnsafe.vkDestroyBufferView(device, view, null);
}
