using Sia.Graphics;

namespace Sia.Vulkan;

public sealed partial class VkGraphicsDevice
{
    private VkFence _completion;
    private bool _fencePending;
    private VkCommandBuffer _deferredCommands;
    private VulkanSwapChain? _pendingFrame;

    protected override void SubmitCore(VkCommandBuffer commands)
    {
        try {
            Synchronize(commands, VkPipelineStageFlags.VK_PIPELINE_STAGE_HOST_BIT, VkAccessFlags.VK_ACCESS_HOST_READ_BIT);
            Vk.EndCommandBuffer(commands);
            if (_completion == default) _completion = Vk.CreateFence(Device);
            else Vk.ResetFences(Device, [_completion]);

            if (_pendingFrame == null) Vk.Submit(_queue, commands, _completion);
            else _pendingFrame.Submit(commands, _completion);
            _fencePending = true;
        }
        catch (VulkanException ex) when (ex.Result == VkResult.VK_ERROR_DEVICE_LOST) {
            throw SubmissionLost(ex);
        }
    }

    private DeviceLostException SubmissionLost(VulkanException error)
    {
        _lost = true;
        _fencePending = false;
        return new DeviceLostException("The Vulkan device was lost during submission.", error);
    }

    // TrackSubmission records the ticket before waiting. On failure it retains
    // the batch's leases and CheckIdle retries this fence before any reuse.
    protected override Task CompletionCore()
    {
        if (!_fencePending) return Task.CompletedTask; // Mapped uploads have no queue work.
        try {
            WaitForSubmission();
            _initializedImages.UnionWith(_pendingImages);
            _fencePending = false;
        }
        catch (VulkanException ex) when (ex.Result == VkResult.VK_ERROR_DEVICE_LOST) {
            throw SubmissionLost(ex);
        }
        finally {
            if (!_fencePending && _deferredCommands != default) {
                FreeCommands(_deferredCommands);
                _deferredCommands = default;
            }
        }
        return Task.CompletedTask;
    }

    private void WaitForSubmission()
    {
        var result = Vk.WaitForFences(Device, [_completion]);
        if (result == VkResult.VK_SUCCESS) return;
        if (result == VkResult.VK_ERROR_DEVICE_LOST) Vk.Check(result, nameof(Vk.WaitForFences));

        try {
            Vk.WaitIdle(_queue);
        }
        catch (VulkanException ex) when (ex.Result != VkResult.VK_ERROR_DEVICE_LOST) {
            // The fence may have signaled despite the queue error. Never spin on a driver failure.
            var status = Vk.GetFenceStatus(Device, _completion);
            if (status == VkResult.VK_NOT_READY) throw;
            Vk.Check(status, nameof(Vk.GetFenceStatus));
        }
    }

    protected override void EndCore(VkCommandBuffer commands)
    {
        _pendingFrame = null;
        if (_fencePending) _deferredCommands = commands;
        else FreeCommands(commands);
    }

    private void FreeCommands(VkCommandBuffer commands)
    {
        _pendingImages.Clear();
        Vk.FreeCommandBuffers(Device, _pool, [commands]);
    }
}
