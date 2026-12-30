using System.Text;
using Sia.Graphics;

namespace Sia.Vulkan;

public sealed partial class VkGraphicsDevice
{
    private unsafe VkRenderPass CreateRenderPass(VkFormat format, LoadOp load, StoreOp store)
    {
        var attachment = new VkAttachmentDescription {
            Format = format,
            Samples = VkSampleCountFlagBits.VK_SAMPLE_COUNT_1_BIT,
            LoadOp = load == LoadOp.Load ? VkAttachmentLoadOp.VK_ATTACHMENT_LOAD_OP_LOAD
                : VkAttachmentLoadOp.VK_ATTACHMENT_LOAD_OP_CLEAR,
            StoreOp = store == StoreOp.Store ? VkAttachmentStoreOp.VK_ATTACHMENT_STORE_OP_STORE
                : VkAttachmentStoreOp.VK_ATTACHMENT_STORE_OP_DONT_CARE,
            StencilLoadOp = VkAttachmentLoadOp.VK_ATTACHMENT_LOAD_OP_DONT_CARE,
            StencilStoreOp = VkAttachmentStoreOp.VK_ATTACHMENT_STORE_OP_DONT_CARE,
            InitialLayout = VkImageLayout.VK_IMAGE_LAYOUT_GENERAL,
            FinalLayout = VkImageLayout.VK_IMAGE_LAYOUT_GENERAL
        };
        var color = new VkAttachmentReference { Layout = VkImageLayout.VK_IMAGE_LAYOUT_GENERAL };
        var subpass = new VkSubpassDescription {
            PipelineBindPoint = VkPipelineBindPoint.VK_PIPELINE_BIND_POINT_GRAPHICS,
            ColorAttachmentCount = 1,
            ColorAttachments = &color
        };
        return Vk.CreateRenderPass(Device, new VkRenderPassCreateInfo {
            SType = VkStructureType.VK_STRUCTURE_TYPE_RENDER_PASS_CREATE_INFO,
            AttachmentCount = 1,
            Attachments = &attachment,
            SubpassCount = 1,
            Subpasses = &subpass
        });
    }

    private unsafe VkPipeline CreateGraphicsPipeline(VkPipelineLayout layout, VkShaderModule vertex,
        string vertexEntry, VkShaderModule fragment, string fragmentEntry, VkFormat color)
    {
        var inputs = new VkPipelineVertexInputStateCreateInfo {
            SType = VkStructureType.VK_STRUCTURE_TYPE_PIPELINE_VERTEX_INPUT_STATE_CREATE_INFO
        };
        var assembly = new VkPipelineInputAssemblyStateCreateInfo {
            SType = VkStructureType.VK_STRUCTURE_TYPE_PIPELINE_INPUT_ASSEMBLY_STATE_CREATE_INFO,
            Topology = VkPrimitiveTopology.VK_PRIMITIVE_TOPOLOGY_TRIANGLE_LIST
        };
        var viewport = new VkPipelineViewportStateCreateInfo {
            SType = VkStructureType.VK_STRUCTURE_TYPE_PIPELINE_VIEWPORT_STATE_CREATE_INFO,
            ViewportCount = 1,
            ScissorCount = 1
        };
        var rasterizer = new VkPipelineRasterizationStateCreateInfo {
            SType = VkStructureType.VK_STRUCTURE_TYPE_PIPELINE_RASTERIZATION_STATE_CREATE_INFO,
            PolygonMode = VkPolygonMode.VK_POLYGON_MODE_FILL,
            LineWidth = 1
        };
        var samples = new VkPipelineMultisampleStateCreateInfo {
            SType = VkStructureType.VK_STRUCTURE_TYPE_PIPELINE_MULTISAMPLE_STATE_CREATE_INFO,
            RasterizationSamples = VkSampleCountFlagBits.VK_SAMPLE_COUNT_1_BIT
        };
        var output = new VkPipelineColorBlendAttachmentState {
            ColorWriteMask = VkColorComponentFlags.VK_COLOR_COMPONENT_R_BIT | VkColorComponentFlags.VK_COLOR_COMPONENT_G_BIT
                | VkColorComponentFlags.VK_COLOR_COMPONENT_B_BIT | VkColorComponentFlags.VK_COLOR_COMPONENT_A_BIT
        };
        var blend = new VkPipelineColorBlendStateCreateInfo {
            SType = VkStructureType.VK_STRUCTURE_TYPE_PIPELINE_COLOR_BLEND_STATE_CREATE_INFO,
            AttachmentCount = 1,
            Attachments = &output
        };
        var states = stackalloc VkDynamicState[] {
            VkDynamicState.VK_DYNAMIC_STATE_VIEWPORT, VkDynamicState.VK_DYNAMIC_STATE_SCISSOR
        };
        var dynamicState = new VkPipelineDynamicStateCreateInfo {
            SType = VkStructureType.VK_STRUCTURE_TYPE_PIPELINE_DYNAMIC_STATE_CREATE_INFO,
            DynamicStateCount = 2,
            DynamicStates = states
        };

        // Load and store operations do not affect render pass compatibility.
        var pass = CreateRenderPass(color, LoadOp.Clear, StoreOp.Store);
        try {
            fixed (byte* vs = Encoding.UTF8.GetBytes(vertexEntry + '\0'))
            fixed (byte* fs = Encoding.UTF8.GetBytes(fragmentEntry + '\0')) {
                var stages = stackalloc VkPipelineShaderStageCreateInfo[] {
                    new() {
                        SType = VkStructureType.VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO,
                        Stage = VkShaderStageFlagBits.VK_SHADER_STAGE_VERTEX_BIT,
                        Module = vertex,
                        Name = vs
                    },
                    new() {
                        SType = VkStructureType.VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO,
                        Stage = VkShaderStageFlagBits.VK_SHADER_STAGE_FRAGMENT_BIT,
                        Module = fragment,
                        Name = fs
                    }
                };
                return Vk.CreateGraphicsPipeline(Device, new VkGraphicsPipelineCreateInfo {
                    SType = VkStructureType.VK_STRUCTURE_TYPE_GRAPHICS_PIPELINE_CREATE_INFO,
                    StageCount = 2,
                    Stages = stages,
                    VertexInputState = &inputs,
                    InputAssemblyState = &assembly,
                    ViewportState = &viewport,
                    RasterizationState = &rasterizer,
                    MultisampleState = &samples,
                    ColorBlendState = &blend,
                    DynamicState = &dynamicState,
                    Layout = layout,
                    RenderPass = pass
                });
            }
        }
        finally {
            Vk.DestroyRenderPass(Device, pass);
        }
    }
}
