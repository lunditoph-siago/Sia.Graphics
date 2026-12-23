namespace Sia.Vulkan;

public static unsafe partial class Vk
{
    public static void CopyBuffer(
        VkCommandBuffer commands, VkBuffer source, VkBuffer destination, scoped ReadOnlySpan<VkBufferCopy> regions)
    {
        if (regions.IsEmpty) return;
        fixed (VkBufferCopy* data = regions) {
            VkUnsafe.vkCmdCopyBuffer(commands, source, destination, (uint)regions.Length, data);
        }
    }

    public static void CopyBuffer(
        VkCommandBuffer commands, VkBuffer source, VkBuffer destination, ulong byteCount,
        ulong sourceByteOffset = 0, ulong destinationByteOffset = 0)
    {
        ArgumentOutOfRangeException.ThrowIfZero(byteCount);
        var region = new VkBufferCopy {
            SrcOffset = sourceByteOffset,
            DstOffset = destinationByteOffset,
            Size = byteCount
        };
        VkUnsafe.vkCmdCopyBuffer(commands, source, destination, 1, &region);
    }

    public static void FillBuffer(VkCommandBuffer commands, VkBuffer buffer, uint value,
        ulong byteOffset = 0, ulong byteCount = ulong.MaxValue)
    {
        if (byteOffset % 4 != 0) throw new ArgumentOutOfRangeException(nameof(byteOffset));
        if (byteCount == 0 || (byteCount != ulong.MaxValue && byteCount % 4 != 0))
            throw new ArgumentOutOfRangeException(nameof(byteCount));

        VkUnsafe.vkCmdFillBuffer(commands, buffer, byteOffset, byteCount, value);
    }

    public static void UpdateBuffer<T>(
        VkCommandBuffer commands, VkBuffer buffer, scoped ReadOnlySpan<T> data, ulong byteOffset = 0)
        where T : unmanaged
    {
        if (data.IsEmpty) return;
        if (byteOffset % 4 != 0) throw new ArgumentOutOfRangeException(nameof(byteOffset));
        var size = (ulong)data.Length * (ulong)sizeof(T);
        if (size > 65536 || size % 4 != 0)
            throw new ArgumentException("Update data must be a multiple of 4 bytes up to 65536 bytes.", nameof(data));

        fixed (T* ptr = data) {
            VkUnsafe.vkCmdUpdateBuffer(commands, buffer, byteOffset, size, ptr);
        }
    }

    public static void CopyImage(
        VkCommandBuffer commands, VkImage source, VkImageLayout sourceLayout,
        VkImage destination, VkImageLayout destinationLayout, scoped ReadOnlySpan<VkImageCopy> regions)
    {
        if (regions.IsEmpty) return;
        fixed (VkImageCopy* data = regions) {
            VkUnsafe.vkCmdCopyImage(commands, source, sourceLayout, destination, destinationLayout,
                (uint)regions.Length, data);
        }
    }

    public static void CopyBufferToImage(
        VkCommandBuffer commands, VkBuffer source, VkImage destination,
        VkImageLayout layout, scoped ReadOnlySpan<VkBufferImageCopy> regions)
    {
        if (regions.IsEmpty) return;
        fixed (VkBufferImageCopy* data = regions) {
            VkUnsafe.vkCmdCopyBufferToImage(commands, source, destination, layout, (uint)regions.Length, data);
        }
    }

    public static void CopyImageToBuffer(
        VkCommandBuffer commands, VkImage source, VkImageLayout layout,
        VkBuffer destination, scoped ReadOnlySpan<VkBufferImageCopy> regions)
    {
        if (regions.IsEmpty) return;
        fixed (VkBufferImageCopy* data = regions) {
            VkUnsafe.vkCmdCopyImageToBuffer(commands, source, layout, destination, (uint)regions.Length, data);
        }
    }
}
