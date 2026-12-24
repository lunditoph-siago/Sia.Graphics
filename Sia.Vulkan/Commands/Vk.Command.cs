namespace Sia.Vulkan;

public static unsafe partial class Vk
{
    public static VkCommandPool CreateCommandPool(
        VkDevice device, uint queueFamilyIndex, VkCommandPoolCreateFlags flags = default)
    {
        var info = new VkCommandPoolCreateInfo {
            SType = VkStructureType.VK_STRUCTURE_TYPE_COMMAND_POOL_CREATE_INFO,
            QueueFamilyIndex = queueFamilyIndex,
            Flags = flags
        };
        return CreateCommandPool(device, in info);
    }

    public static VkCommandPool CreateCommandPool(VkDevice device, in VkCommandPoolCreateInfo info)
    {
        VkCommandPool pool;
        fixed (VkCommandPoolCreateInfo* ptr = &info) {
            Check(VkUnsafe.vkCreateCommandPool(device, ptr, null, &pool));
        }
        return pool;
    }

    public static void DestroyCommandPool(VkDevice device, VkCommandPool pool)
        => VkUnsafe.vkDestroyCommandPool(device, pool, null);

    public static void ResetCommandPool(VkDevice device, VkCommandPool pool, VkCommandPoolResetFlags flags = default)
        => Check(VkUnsafe.vkResetCommandPool(device, pool, flags));

    public static VkCommandBuffer AllocateCommandBuffer(
        VkDevice device,
        VkCommandPool pool,
        VkCommandBufferLevel level = VkCommandBufferLevel.VK_COMMAND_BUFFER_LEVEL_PRIMARY)
    {
        var info = new VkCommandBufferAllocateInfo {
            SType = VkStructureType.VK_STRUCTURE_TYPE_COMMAND_BUFFER_ALLOCATE_INFO,
            CommandPool = pool,
            Level = level,
            CommandBufferCount = 1
        };
        VkCommandBuffer commands;
        Check(VkUnsafe.vkAllocateCommandBuffers(device, &info, &commands));
        return commands;
    }

    public static void FreeCommandBuffers(
        VkDevice device, VkCommandPool pool, scoped ReadOnlySpan<VkCommandBuffer> buffers)
    {
        if (buffers.IsEmpty) return;
        fixed (VkCommandBuffer* data = buffers) {
            VkUnsafe.vkFreeCommandBuffers(device, pool, (uint)buffers.Length, data);
        }
    }

    public static void BeginCommandBuffer(VkCommandBuffer commands, VkCommandBufferUsageFlags flags = default)
    {
        var info = new VkCommandBufferBeginInfo {
            SType = VkStructureType.VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO,
            Flags = flags
        };
        BeginCommandBuffer(commands, in info);
    }

    public static void BeginCommandBuffer(VkCommandBuffer commands, in VkCommandBufferBeginInfo info)
    {
        fixed (VkCommandBufferBeginInfo* ptr = &info) {
            Check(VkUnsafe.vkBeginCommandBuffer(commands, ptr));
        }
    }

    public static void EndCommandBuffer(VkCommandBuffer commands)
        => Check(VkUnsafe.vkEndCommandBuffer(commands));

    public static void ResetCommandBuffer(VkCommandBuffer commands, VkCommandBufferResetFlags flags = default)
        => Check(VkUnsafe.vkResetCommandBuffer(commands, flags));

    public static void BindPipeline(VkCommandBuffer commands, VkPipelineBindPoint bindPoint, VkPipeline pipeline)
        => VkUnsafe.vkCmdBindPipeline(commands, bindPoint, pipeline);

    public static void BindDescriptorSets(
        VkCommandBuffer commands,
        VkPipelineBindPoint bindPoint,
        VkPipelineLayout layout,
        uint firstSet,
        scoped ReadOnlySpan<VkDescriptorSet> sets,
        scoped ReadOnlySpan<uint> dynamicOffsets = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(sets.Length);
        fixed (VkDescriptorSet* setData = sets)
        fixed (uint* offsets = dynamicOffsets) {
            VkUnsafe.vkCmdBindDescriptorSets(commands, bindPoint, layout, firstSet,
                (uint)sets.Length, setData, (uint)dynamicOffsets.Length, offsets);
        }
    }

    /// <summary>The bytes of T must match the shader ABI and a range declared in layout.</summary>
    public static void PushConstants<T>(
        VkCommandBuffer commands, VkPipelineLayout layout, VkShaderStageFlags stages, in T value, uint byteOffset = 0)
        where T : unmanaged
    {
        ValidatePushConstants(stages, byteOffset, (uint)sizeof(T));
        fixed (T* data = &value) {
            VkUnsafe.vkCmdPushConstants(commands, layout, stages, byteOffset, (uint)sizeof(T), data);
        }
    }

    /// <summary>Writes at the start of the supplied pipeline layout range.</summary>
    public static void PushConstants<T>(
        VkCommandBuffer commands, VkPipelineLayout layout, in VkPushConstantRange range, in T value)
        where T : unmanaged
    {
        ValidatePushConstants(range.StageFlags, range.Offset, range.Size);
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)sizeof(T), range.Size);
        PushConstants(commands, layout, range.StageFlags, in value, range.Offset);
    }

    public static void PipelineBarrier(
        VkCommandBuffer commands,
        VkPipelineStageFlags source,
        VkPipelineStageFlags destination,
        scoped ReadOnlySpan<VkMemoryBarrier> memory = default,
        scoped ReadOnlySpan<VkBufferMemoryBarrier> buffers = default,
        scoped ReadOnlySpan<VkImageMemoryBarrier> images = default,
        VkDependencyFlags flags = default)
    {
        fixed (VkMemoryBarrier* memoryData = memory)
        fixed (VkBufferMemoryBarrier* bufferData = buffers)
        fixed (VkImageMemoryBarrier* imageData = images) {
            VkUnsafe.vkCmdPipelineBarrier(commands, source, destination, flags,
                (uint)memory.Length, memoryData, (uint)buffers.Length, bufferData, (uint)images.Length, imageData);
        }
    }
}
