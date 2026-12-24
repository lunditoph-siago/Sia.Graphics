using System.Runtime.CompilerServices;

namespace Sia.Vulkan;

public static unsafe partial class Vk
{
    internal static void Check(VkResult result, [CallerMemberName] string operation = "")
    {
        if (result != VkResult.VK_SUCCESS)
            throw new VulkanException(result, operation);
    }
}
