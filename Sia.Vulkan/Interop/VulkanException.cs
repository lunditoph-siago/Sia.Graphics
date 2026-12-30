namespace Sia.Vulkan;

public sealed class VulkanException(VkResult result, string operation)
    : Exception($"{operation} returned {result} ({(int)result}).")
{
    public VkResult Result { get; } = result;

    public string Operation { get; } = operation;
}
