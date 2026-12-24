namespace Sia.Vulkan;

public static unsafe partial class Vk
{
    public static VkShaderModule CreateShaderModule(VkDevice device, scoped ReadOnlySpan<uint> code)
    {
        ArgumentOutOfRangeException.ThrowIfZero(code.Length);
        fixed (uint* data = code) {
            var info = new VkShaderModuleCreateInfo {
                SType = VkStructureType.VK_STRUCTURE_TYPE_SHADER_MODULE_CREATE_INFO,
                CodeSize = checked((nuint)code.Length * sizeof(uint)),
                Code = data
            };
            return CreateShaderModule(device, in info);
        }
    }

    public static VkShaderModule CreateShaderModule(VkDevice device, in VkShaderModuleCreateInfo info)
    {
        VkShaderModule shader;
        fixed (VkShaderModuleCreateInfo* ptr = &info) {
            Check(VkUnsafe.vkCreateShaderModule(device, ptr, null, &shader));
        }
        return shader;
    }

    public static void DestroyShaderModule(VkDevice device, VkShaderModule shader)
        => VkUnsafe.vkDestroyShaderModule(device, shader, null);
}
