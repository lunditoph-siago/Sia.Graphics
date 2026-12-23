namespace Sia.Vulkan;

public static unsafe partial class Vk
{
    public static bool TryFindMemoryType(
        in VkPhysicalDeviceMemoryProperties properties,
        uint typeBits,
        VkMemoryPropertyFlags required,
        out uint index)
    {
        for (var i = 0; i < properties.MemoryTypeCount; ++i) {
            if ((typeBits & (1u << i)) == 0) continue;
            if ((properties.MemoryTypes[i].PropertyFlags & required) != required) continue;

            index = (uint)i;
            return true;
        }
        index = 0;
        return false;
    }

    public static VkDeviceMemory AllocateMemory(VkDevice device, ulong size, uint memoryTypeIndex)
    {
        ArgumentOutOfRangeException.ThrowIfZero(size);
        var info = new VkMemoryAllocateInfo {
            SType = VkStructureType.VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO,
            AllocationSize = size,
            MemoryTypeIndex = memoryTypeIndex
        };
        return AllocateMemory(device, in info);
    }

    public static VkDeviceMemory AllocateMemory(VkDevice device, in VkMemoryAllocateInfo info)
    {
        VkDeviceMemory memory;
        fixed (VkMemoryAllocateInfo* ptr = &info) {
            Check(VkUnsafe.vkAllocateMemory(device, ptr, null, &memory));
        }
        return memory;
    }

    public static void FreeMemory(VkDevice device, VkDeviceMemory memory)
        => VkUnsafe.vkFreeMemory(device, memory, null);

    /// <summary>
    /// Maps count elements at a byte offset. The span expires on unmap.
    /// For non-coherent memory, flush or invalidate atom-aligned ranges as appropriate.
    /// </summary>
    public static Span<T> MapMemory<T>(VkDevice device, VkDeviceMemory memory, int count, ulong offset = 0)
        where T : unmanaged
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        var size = (ulong)count * (ulong)sizeof(T);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(offset, ulong.MaxValue - size);
        void* data;
        Check(VkUnsafe.vkMapMemory(device, memory, offset, size, 0, &data));
        return new Span<T>(data, count);
    }

    public static void UnmapMemory(VkDevice device, VkDeviceMemory memory)
        => VkUnsafe.vkUnmapMemory(device, memory);

    public static void FlushMappedMemoryRanges(VkDevice device, scoped ReadOnlySpan<VkMappedMemoryRange> ranges)
    {
        if (ranges.IsEmpty) return;
        fixed (VkMappedMemoryRange* data = ranges) {
            Check(VkUnsafe.vkFlushMappedMemoryRanges(device, (uint)ranges.Length, data));
        }
    }

    public static void InvalidateMappedMemoryRanges(VkDevice device, scoped ReadOnlySpan<VkMappedMemoryRange> ranges)
    {
        if (ranges.IsEmpty) return;
        fixed (VkMappedMemoryRange* data = ranges) {
            Check(VkUnsafe.vkInvalidateMappedMemoryRanges(device, (uint)ranges.Length, data));
        }
    }
}
