namespace Sia.Vulkan;

public static unsafe partial class Vk
{
    public static VkSampler CreateSampler(VkDevice device, in VkSamplerCreateInfo info)
    {
        VkSampler sampler;
        fixed (VkSamplerCreateInfo* ptr = &info) {
            Check(VkUnsafe.vkCreateSampler(device, ptr, null, &sampler));
        }
        return sampler;
    }

    public static void DestroySampler(VkDevice device, VkSampler sampler)
        => VkUnsafe.vkDestroySampler(device, sampler, null);
}
