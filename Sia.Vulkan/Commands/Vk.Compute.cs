using Sia.Graphics;

namespace Sia.Vulkan;

public static unsafe partial class Vk
{
    public static void Dispatch(VkCommandBuffer commands, uint x, uint y = 1, uint z = 1)
        => VkUnsafe.vkCmdDispatch(commands, x, y, z);

    public static void Dispatch(VkCommandBuffer commands, Grid groups)
        => Dispatch(commands, groups.X, groups.Y, groups.Z);

    public static void DispatchIndirect(VkCommandBuffer commands, VkBuffer buffer, ulong offset = 0)
        => VkUnsafe.vkCmdDispatchIndirect(commands, buffer, offset);
}
