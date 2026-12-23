using System.Text;

using Sia.Shader;
using Sia.Shader.Layout;

namespace Sia.Vulkan;

public static unsafe partial class Vk
{
    private static void ValidatePushConstants(VkShaderStageFlags stages, uint byteOffset, uint size)
    {
        if (stages == 0) throw new ArgumentOutOfRangeException(nameof(stages));
        if (byteOffset % 4 != 0) throw new ArgumentOutOfRangeException(nameof(byteOffset));
        if (size == 0 || size % 4 != 0 || size > uint.MaxValue - byteOffset)
            throw new ArgumentOutOfRangeException(nameof(size));
    }

    public static VkPipelineLayout CreatePipelineLayout(
        VkDevice device,
        scoped ReadOnlySpan<VkDescriptorSetLayout> setLayouts = default,
        scoped ReadOnlySpan<VkPushConstantRange> pushConstantRanges = default)
    {
        var stages = default(VkShaderStageFlags);
        foreach (var range in pushConstantRanges) {
            ValidatePushConstants(range.StageFlags, range.Offset, range.Size);
            if ((stages & range.StageFlags) != 0)
                throw new ArgumentException("Only one push constant range per stage is allowed.", nameof(pushConstantRanges));
            stages |= range.StageFlags;
        }

        fixed (VkDescriptorSetLayout* layouts = setLayouts)
        fixed (VkPushConstantRange* ranges = pushConstantRanges) {
            var info = new VkPipelineLayoutCreateInfo {
                SType = VkStructureType.VK_STRUCTURE_TYPE_PIPELINE_LAYOUT_CREATE_INFO,
                SetLayoutCount = (uint)setLayouts.Length,
                SetLayouts = layouts,
                PushConstantRangeCount = (uint)pushConstantRanges.Length,
                PushConstantRanges = ranges
            };
            return CreatePipelineLayout(device, in info);
        }
    }

    public static VkPipelineLayout CreatePipelineLayout(VkDevice device, in VkPipelineLayoutCreateInfo info)
    {
        VkPipelineLayout layout;
        fixed (VkPipelineLayoutCreateInfo* ptr = &info) {
            Check(VkUnsafe.vkCreatePipelineLayout(device, ptr, null, &layout));
        }
        return layout;
    }

    public static void DestroyPipelineLayout(VkDevice device, VkPipelineLayout layout)
        => VkUnsafe.vkDestroyPipelineLayout(device, layout, null);

    public static VkPipeline CreateComputePipeline(
        VkDevice device,
        VkPipelineLayout layout,
        VkShaderModule module,
        in ShaderEntry entry,
        VkPipelineCache cache = default)
    {
        if (entry.Stage != ShaderStage.Compute || string.IsNullOrWhiteSpace(entry.Name) || entry.Name.Contains('\0'))
            throw new ArgumentException("Expected a named compute entry.", nameof(entry));
        fixed (byte* name = Encoding.UTF8.GetBytes(entry.Name + '\0')) {
            var info = new VkComputePipelineCreateInfo {
                SType = VkStructureType.VK_STRUCTURE_TYPE_COMPUTE_PIPELINE_CREATE_INFO,
                Layout = layout,
                Stage = new VkPipelineShaderStageCreateInfo {
                    SType = VkStructureType.VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO,
                    Stage = VkShaderStageFlagBits.VK_SHADER_STAGE_COMPUTE_BIT,
                    Module = module,
                    Name = name
                }
            };
            return CreateComputePipeline(device, in info, cache);
        }
    }

    public static VkPipeline CreateComputePipeline(
        VkDevice device, in VkComputePipelineCreateInfo info, VkPipelineCache cache = default)
    {
        Check(CreateComputePipeline(device, in info, out var pipeline, cache));
        return pipeline;
    }

    public static VkResult CreateComputePipeline(
        VkDevice device, in VkComputePipelineCreateInfo info, out VkPipeline pipeline, VkPipelineCache cache = default)
    {
        fixed (VkComputePipelineCreateInfo* ptr = &info)
        fixed (VkPipeline* output = &pipeline) {
            return VkUnsafe.vkCreateComputePipelines(device, cache, 1, ptr, null, output);
        }
    }

    public static VkPipeline CreateGraphicsPipeline(
        VkDevice device, in VkGraphicsPipelineCreateInfo info, VkPipelineCache cache = default)
    {
        Check(CreateGraphicsPipeline(device, in info, out var pipeline, cache));
        return pipeline;
    }

    public static VkResult CreateGraphicsPipeline(
        VkDevice device, in VkGraphicsPipelineCreateInfo info, out VkPipeline pipeline, VkPipelineCache cache = default)
    {
        fixed (VkGraphicsPipelineCreateInfo* ptr = &info)
        fixed (VkPipeline* output = &pipeline) {
            return VkUnsafe.vkCreateGraphicsPipelines(device, cache, 1, ptr, null, output);
        }
    }

    public static void DestroyPipeline(VkDevice device, VkPipeline pipeline)
        => VkUnsafe.vkDestroyPipeline(device, pipeline, null);

    public static VkPipelineCache CreatePipelineCache(VkDevice device, in VkPipelineCacheCreateInfo info)
    {
        VkPipelineCache cache;
        fixed (VkPipelineCacheCreateInfo* ptr = &info) {
            Check(VkUnsafe.vkCreatePipelineCache(device, ptr, null, &cache));
        }
        return cache;
    }

    public static void DestroyPipelineCache(VkDevice device, VkPipelineCache cache)
        => VkUnsafe.vkDestroyPipelineCache(device, cache, null);

    public static VkRenderPass CreateRenderPass(VkDevice device, in VkRenderPassCreateInfo info)
    {
        VkRenderPass renderPass;
        fixed (VkRenderPassCreateInfo* ptr = &info) {
            Check(VkUnsafe.vkCreateRenderPass(device, ptr, null, &renderPass));
        }
        return renderPass;
    }

    public static void DestroyRenderPass(VkDevice device, VkRenderPass renderPass)
        => VkUnsafe.vkDestroyRenderPass(device, renderPass, null);

    public static VkFramebuffer CreateFramebuffer(VkDevice device, in VkFramebufferCreateInfo info)
    {
        VkFramebuffer framebuffer;
        fixed (VkFramebufferCreateInfo* ptr = &info) {
            Check(VkUnsafe.vkCreateFramebuffer(device, ptr, null, &framebuffer));
        }
        return framebuffer;
    }

    public static void DestroyFramebuffer(VkDevice device, VkFramebuffer framebuffer)
        => VkUnsafe.vkDestroyFramebuffer(device, framebuffer, null);
}
