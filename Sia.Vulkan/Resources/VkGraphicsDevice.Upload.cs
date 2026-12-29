namespace Sia.Vulkan;

public sealed partial class VkGraphicsDevice
{
    protected override void UploadCore(VkBufferAllocation buffer, ulong byteOffset, scoped ReadOnlySpan<byte> data)
    {
        // An idle queue permits a direct host write. Otherwise order the copy after
        // outstanding reads without waiting for every frame on the CPU.
        if (_inFlight.Count != 0) PollCore();
        if (_inFlight.Count == 0) {
            var mapped = Vk.MapMemory<byte>(Device, buffer.Memory, data.Length, byteOffset);
            try {
                data.CopyTo(mapped);
            }
            finally {
                Vk.UnmapMemory(Device, buffer.Memory);
            }
            return;
        }

        var commands = BeginCore();
        try {
            UploadCore(commands, buffer, byteOffset, data);
            SubmitCore(commands);
        }
        finally {
            EndCore(commands);
        }
    }

    protected override void UploadCore(VkCommandBuffer commands, VkBufferAllocation destination,
        ulong byteOffset, scoped ReadOnlySpan<byte> data)
    {
        var source = Recording.Stage(data);
        Synchronize(commands, VkPipelineStageFlags.VK_PIPELINE_STAGE_TRANSFER_BIT, VkAccessFlags.VK_ACCESS_TRANSFER_WRITE_BIT);
        Vk.CopyBuffer(commands, source.Buffer, destination.Buffer, source.Range, source.Offset, byteOffset);
    }

    private sealed partial class Frame
    {
        private const int k_UploadBudget = 1024 * 1024;
        private readonly List<(VkBufferAllocation Allocation, nint Data, uint Capacity)> _uploads = [];
        private long _uploadBytes;
        private int _page;
        private uint _offset;

        public unsafe VkDescriptorBufferInfo Stage(ReadOnlySpan<byte> bytes, uint alignment = 4)
        {
            var start = (_offset + alignment - 1) & ~(alignment - 1);
            if (_offset != 0 && start + bytes.Length > _uploads[_page].Capacity) {
                _page++;
                start = 0;
            }
            if (_page == _uploads.Count || _uploads[_page].Capacity < bytes.Length)
                AllocatePage(bytes.Length);
            var (allocation, mapped, _) = _uploads[_page];
            bytes.CopyTo(new Span<byte>((byte*)mapped + start, bytes.Length));
            _offset = start + (uint)bytes.Length;
            return new() { Buffer = allocation.Buffer, Offset = start, Range = (ulong)bytes.Length };
        }

        private unsafe void AllocatePage(int length)
        {
            // Replace an undersized page only at an unused cursor. Earlier pages
            // may still be referenced by commands in this recording.
            if (_page < _uploads.Count) ReleasePage(_page);
            _uploads.EnsureCapacity(_uploads.Count + 1);
            const int quantum = 16 * 1024;
            var capacity = length > k_UploadBudget ? length : Math.Max(64 * 1024, (length + quantum - 1) & -quantum);
            var page = device.AllocateBuffer((ulong)capacity, VkBufferUsageFlags.VK_BUFFER_USAGE_UNIFORM_BUFFER_BIT
                | VkBufferUsageFlags.VK_BUFFER_USAGE_TRANSFER_SRC_BIT);
            try {
                fixed (byte* data = Vk.MapMemory<byte>(device.Device, page.Memory, capacity))
                    _uploads.Insert(_page, (page, (nint)data, (uint)capacity));
                _uploadBytes += capacity;
            }
            catch {
                device.DestroyBufferCore(page);
                throw;
            }
        }

        private void ReleasePage(int index)
        {
            var page = _uploads[index];
            Vk.UnmapMemory(device.Device, page.Allocation.Memory);
            device.DestroyBufferCore(page.Allocation);
            _uploadBytes -= page.Capacity;
            _uploads.RemoveAt(index);
        }

        // Called only after retirement or when abandoning an unsubmitted recording.
        public void ResetUploads(int budget = k_UploadBudget)
        {
            while (_uploadBytes > budget) ReleasePage(_uploads.Count - 1);
            _page = 0;
            _offset = 0;
        }
    }
}
