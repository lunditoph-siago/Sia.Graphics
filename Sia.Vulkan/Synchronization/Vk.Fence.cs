namespace Sia.Vulkan;

public static unsafe partial class Vk
{
    public static VkFence CreateFence(VkDevice device, bool signaled = false)
    {
        var info = new VkFenceCreateInfo {
            SType = VkStructureType.VK_STRUCTURE_TYPE_FENCE_CREATE_INFO,
            Flags = signaled ? VkFenceCreateFlags.VK_FENCE_CREATE_SIGNALED_BIT : 0
        };
        return CreateFence(device, in info);
    }

    public static VkFence CreateFence(VkDevice device, in VkFenceCreateInfo info)
    {
        VkFence fence;
        fixed (VkFenceCreateInfo* ptr = &info) {
            Check(VkUnsafe.vkCreateFence(device, ptr, null, &fence));
        }
        return fence;
    }

    public static void DestroyFence(VkDevice device, VkFence fence)
        => VkUnsafe.vkDestroyFence(device, fence, null);

    public static VkResult GetFenceStatus(VkDevice device, VkFence fence)
        => VkUnsafe.vkGetFenceStatus(device, fence);

    public static VkResult WaitForFences(
        VkDevice device,
        scoped ReadOnlySpan<VkFence> fences,
        bool waitAll = true,
        ulong timeout = ulong.MaxValue)
    {
        ArgumentOutOfRangeException.ThrowIfZero(fences.Length);
        fixed (VkFence* data = fences) {
            return VkUnsafe.vkWaitForFences(device, (uint)fences.Length, data, waitAll ? 1u : 0u, timeout);
        }
    }

    public static void ResetFences(VkDevice device, scoped ReadOnlySpan<VkFence> fences)
    {
        if (fences.IsEmpty) return;
        fixed (VkFence* data = fences) {
            Check(VkUnsafe.vkResetFences(device, (uint)fences.Length, data));
        }
    }
}
