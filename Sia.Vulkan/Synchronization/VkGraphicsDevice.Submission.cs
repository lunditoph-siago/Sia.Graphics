using Sia.Graphics;

namespace Sia.Vulkan;

public sealed partial class VkGraphicsDevice
{
    private VkFence _completion;
    private VulkanSwapChain? _pendingFrame;

    protected override void SubmitCore(VkCommandBuffer commands)
    {
        try {
            Synchronize(commands, VkPipelineStageFlags.VK_PIPELINE_STAGE_HOST_BIT, VkAccessFlags.VK_ACCESS_HOST_READ_BIT);
            Vk.EndCommandBuffer(commands);
            SubmitAndWait(commands, _pendingFrame);
            _initializedImages.UnionWith(_pendingImages);
        }
        catch (VulkanException ex) when (ex.Result == VkResult.VK_ERROR_DEVICE_LOST) {
            _lost = true;
            throw new DeviceLostException("The Vulkan device was lost during submission.", ex);
        }
    }

    // Synchronous mapped transfers require completion of this submission, not the presentation queue.
    private unsafe void SubmitAndWait(VkCommandBuffer commands, VulkanSwapChain? frame)
    {
        if (_completion == default) _completion = Vk.CreateFence(Device);
        else Vk.ResetFences(Device, [_completion]);

        var wait = frame?.Available ?? default;
        var signal = commands == default ? default : frame?.Finished ?? default;
        var stages = VkPipelineStageFlags.VK_PIPELINE_STAGE_ALL_COMMANDS_BIT;
        var submit = new VkSubmitInfo {
            SType = VkStructureType.VK_STRUCTURE_TYPE_SUBMIT_INFO,
            WaitSemaphoreCount = wait == default ? 0u : 1u,
            WaitSemaphores = &wait,
            WaitDstStageMask = &stages,
            CommandBufferCount = commands == default ? 0u : 1u,
            CommandBuffers = &commands,
            SignalSemaphoreCount = signal == default ? 0u : 1u,
            SignalSemaphores = &signal
        };
        Vk.Submit(_queue, [submit], _completion);
        frame?.ConsumeAcquire();
        var result = Vk.WaitForFences(Device, [_completion]);
        if (result != VkResult.VK_SUCCESS && result != VkResult.VK_ERROR_DEVICE_LOST)
            Vk.WaitIdle(_queue);
        Vk.Check(result);
    }

    protected override void EndCore(VkCommandBuffer commands)
    {
        _pendingImages.Clear();
        _pendingFrame = null;
        Vk.FreeCommandBuffers(Device, _pool, [commands]);
    }
}
