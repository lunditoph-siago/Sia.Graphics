namespace Sia.Vulkan;

public static unsafe partial class Vk
{
    public static void BeginRenderPass(
        VkCommandBuffer commands,
        in VkRenderPassBeginInfo info,
        VkSubpassContents contents = VkSubpassContents.VK_SUBPASS_CONTENTS_INLINE)
    {
        fixed (VkRenderPassBeginInfo* ptr = &info) {
            VkUnsafe.vkCmdBeginRenderPass(commands, ptr, contents);
        }
    }

    public static void NextSubpass(
        VkCommandBuffer commands, VkSubpassContents contents = VkSubpassContents.VK_SUBPASS_CONTENTS_INLINE)
        => VkUnsafe.vkCmdNextSubpass(commands, contents);

    public static void EndRenderPass(VkCommandBuffer commands)
        => VkUnsafe.vkCmdEndRenderPass(commands);

    public static void SetViewport(VkCommandBuffer commands, VkViewport viewport, uint index = 0)
        => VkUnsafe.vkCmdSetViewport(commands, index, 1, &viewport);

    public static void SetScissor(VkCommandBuffer commands, VkRect2D rect, uint index = 0)
        => VkUnsafe.vkCmdSetScissor(commands, index, 1, &rect);

    public static void BindVertexBuffer(VkCommandBuffer commands, uint binding, VkBuffer buffer, ulong offset = 0)
        => VkUnsafe.vkCmdBindVertexBuffers(commands, binding, 1, &buffer, &offset);

    public static void BindIndexBuffer(VkCommandBuffer commands, VkBuffer buffer, VkIndexType indexType, ulong offset = 0)
        => VkUnsafe.vkCmdBindIndexBuffer(commands, buffer, offset, indexType);

    public static void Draw(
        VkCommandBuffer commands, uint vertexCount, uint instanceCount = 1, uint firstVertex = 0, uint firstInstance = 0)
        => VkUnsafe.vkCmdDraw(commands, vertexCount, instanceCount, firstVertex, firstInstance);

    public static void DrawIndexed(
        VkCommandBuffer commands, uint indexCount, uint instanceCount = 1, uint firstIndex = 0,
        int baseVertex = 0, uint firstInstance = 0)
        => VkUnsafe.vkCmdDrawIndexed(commands, indexCount, instanceCount, firstIndex, baseVertex, firstInstance);
}
