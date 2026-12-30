using Sia.Graphics;

namespace Sia.Vulkan;

public sealed partial class VkGraphicsDevice
{
    private const int k_FrameCount = 3;
    private readonly Frame?[] _frames = new Frame?[k_FrameCount];
    private readonly Queue<Frame> _inFlight = new(k_FrameCount);
    private int _slot;
    private ulong _serial;
    private Frame Recording => _frames[_slot]!;
    private Task _completion = Task.CompletedTask;
    private VulkanSwapChain? _pendingFrame;

    private sealed partial class Frame(VkGraphicsDevice device) : IDisposable
    {
        public VkCommandBuffer Commands;
        public VkFence Fence;
        public VkSemaphore Acquire;
        public bool ReadsBack;
        public TaskCompletionSource? Completion;

        public void Begin()
        {
            ReadsBack = false;
            if (Commands == default) Commands = Vk.AllocateCommandBuffer(device.Device, device._pool);
            if (Fence == default) Fence = Vk.CreateFence(device.Device);
            else Vk.ResetFences(device.Device, [Fence]);
            // The pool permits implicit reset after an abandoned recording.
            Vk.BeginCommandBuffer(Commands, VkCommandBufferUsageFlags.VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT);
        }

        public void Dispose()
        {
            ResetUploads(0);
            if (Acquire != default) Vk.DestroySemaphore(device.Device, Acquire);
            if (Fence != default) Vk.DestroyFence(device.Device, Fence);
        }
    }

    protected override VkCommandBuffer BeginCommands()
    {
        try {
            if (_inFlight.Count == k_FrameCount) RetireFrame(wait: true);
            var frame = _frames[_slot] ??= new Frame(this);
            frame.Begin();
            _serial++;
            return frame.Commands;
        }
        catch (VulkanException ex) when (ex.Result == VkResult.VK_ERROR_DEVICE_LOST) {
            throw LoseDevice(ex);
        }
    }

    protected override void SubmitCommands(VkCommandBuffer commands)
    {
        try {
            var frame = Recording;
            if (frame.ReadsBack)
                Synchronize(commands, VkPipelineStageFlags.VK_PIPELINE_STAGE_HOST_BIT, VkAccessFlags.VK_ACCESS_HOST_READ_BIT);
            Vk.EndCommandBuffer(commands);
            _initializedImages.EnsureCapacity(_initializedImages.Count + _pendingImages.Count);
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Submit(commands, _pendingFrame, frame.Fence);
            frame.Completion = completion;
            _inFlight.Enqueue(frame);
            _completion = completion.Task;
            _pendingFrame?.ConsumeAcquire(ref frame.Acquire);
            _initializedImages.UnionWith(_pendingImages);
        }
        catch (VulkanException ex) when (ex.Result == VkResult.VK_ERROR_DEVICE_LOST) {
            throw LoseDevice(ex);
        }
    }

    private unsafe void Submit(VkCommandBuffer commands, VulkanSwapChain? frame, VkFence fence)
    {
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
        Vk.Submit(_queue, [submit], fence);
    }

    protected override void CloseCommands(VkCommandBuffer commands)
    {
        _pendingImages.Clear();
        _pendingFrame = null;
        if (Recording.Completion == null) Recording.ResetUploads();
        else _slot = (_slot + 1) % k_FrameCount;
    }

    protected override Task CaptureQueueCompletion() => _completion;

    protected override void PollQueue()
    {
        while (_inFlight.Count != 0 && RetireFrame(wait: false)) { }
    }

    protected override Task WaitForSubmissionAsync(Task completion, CancellationToken cancellation)
    {
        if (!completion.IsCompleted) PollQueue();
        if (completion.IsCompleted) return completion;
        return Task.Run(() => {
            while (_inFlight.Count != 0 && !completion.IsCompleted)
                RetireFrame(wait: true, cancellation);
            return completion;
        }, cancellation);
    }

    private void Drain()
    {
        while (_inFlight.Count != 0) RetireFrame(wait: true);
    }

    private bool RetireFrame(bool wait, CancellationToken cancellation = default)
    {
        var frame = _inFlight.Peek();
        VkResult result;
        if (wait) {
            do {
                cancellation.ThrowIfCancellationRequested();
                result = Vk.WaitForFences(Device, [frame.Fence],
                    timeout: cancellation.CanBeCanceled ? 1_000_000UL : ulong.MaxValue);
            } while (result == VkResult.VK_TIMEOUT);
        }
        else {
            result = Vk.GetFenceStatus(Device, frame.Fence);
            if (result == VkResult.VK_NOT_READY) return false;
        }
        try {
            if (result == VkResult.VK_ERROR_DEVICE_LOST) Vk.Check(result, nameof(RetireFrame));
            if (result != VkResult.VK_SUCCESS) {
                try { Vk.WaitIdle(_queue); }
                catch (VulkanException ex) when (ex.Result != VkResult.VK_ERROR_DEVICE_LOST) {
                    // Keep the frame and leases pending unless the fence proves completion.
                    var status = Vk.GetFenceStatus(Device, frame.Fence);
                    if (status == VkResult.VK_NOT_READY) throw;
                    Vk.Check(status, nameof(Vk.GetFenceStatus));
                }
            }
        }
        catch (VulkanException ex) when (ex.Result == VkResult.VK_ERROR_DEVICE_LOST) {
            throw LoseDevice(ex);
        }
        _inFlight.Dequeue();
        frame.ResetUploads();
        frame.Completion!.SetResult();
        frame.Completion = null;
        return true;
    }

    private DeviceLostException LoseDevice(VulkanException cause)
    {
        _lost = true;
        var error = new DeviceLostException("The Vulkan device was lost during submission.", cause);
        while (_inFlight.TryDequeue(out var frame)) {
            frame.ResetUploads();
            frame.Completion!.SetException(error);
            frame.Completion = null;
        }
        return error;
    }
}
