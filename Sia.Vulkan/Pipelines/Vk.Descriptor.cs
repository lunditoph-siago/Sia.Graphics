namespace Sia.Vulkan;

public static unsafe partial class Vk
{
    public static VkDescriptorSetLayout CreateDescriptorSetLayout(
        VkDevice device, scoped ReadOnlySpan<VkDescriptorSetLayoutBinding> bindings)
    {
        fixed (VkDescriptorSetLayoutBinding* data = bindings) {
            var info = new VkDescriptorSetLayoutCreateInfo {
                SType = VkStructureType.VK_STRUCTURE_TYPE_DESCRIPTOR_SET_LAYOUT_CREATE_INFO,
                BindingCount = (uint)bindings.Length,
                Bindings = data
            };
            return CreateDescriptorSetLayout(device, in info);
        }
    }

    public static VkDescriptorSetLayout CreateDescriptorSetLayout(VkDevice device, in VkDescriptorSetLayoutCreateInfo info)
    {
        VkDescriptorSetLayout layout;
        fixed (VkDescriptorSetLayoutCreateInfo* ptr = &info) {
            Check(VkUnsafe.vkCreateDescriptorSetLayout(device, ptr, null, &layout));
        }
        return layout;
    }

    public static void DestroyDescriptorSetLayout(VkDevice device, VkDescriptorSetLayout layout)
        => VkUnsafe.vkDestroyDescriptorSetLayout(device, layout, null);

    public static VkDescriptorPool CreateDescriptorPool(
        VkDevice device,
        uint maxSets,
        scoped ReadOnlySpan<VkDescriptorPoolSize> sizes,
        VkDescriptorPoolCreateFlags flags = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(maxSets);
        fixed (VkDescriptorPoolSize* data = sizes) {
            var info = new VkDescriptorPoolCreateInfo {
                SType = VkStructureType.VK_STRUCTURE_TYPE_DESCRIPTOR_POOL_CREATE_INFO,
                Flags = flags,
                MaxSets = maxSets,
                PoolSizeCount = (uint)sizes.Length,
                PoolSizes = data
            };
            return CreateDescriptorPool(device, in info);
        }
    }

    public static VkDescriptorPool CreateDescriptorPool(VkDevice device, in VkDescriptorPoolCreateInfo info)
    {
        VkDescriptorPool pool;
        fixed (VkDescriptorPoolCreateInfo* ptr = &info) {
            Check(VkUnsafe.vkCreateDescriptorPool(device, ptr, null, &pool));
        }
        return pool;
    }

    public static void DestroyDescriptorPool(VkDevice device, VkDescriptorPool pool)
        => VkUnsafe.vkDestroyDescriptorPool(device, pool, null);

    public static void ResetDescriptorPool(VkDevice device, VkDescriptorPool pool)
        => Check(VkUnsafe.vkResetDescriptorPool(device, pool, 0));

    public static VkDescriptorSet AllocateDescriptorSet(
        VkDevice device, VkDescriptorPool pool, VkDescriptorSetLayout layout)
    {
        var info = new VkDescriptorSetAllocateInfo {
            SType = VkStructureType.VK_STRUCTURE_TYPE_DESCRIPTOR_SET_ALLOCATE_INFO,
            DescriptorPool = pool,
            DescriptorSetCount = 1,
            SetLayouts = &layout
        };
        VkDescriptorSet set;
        Check(VkUnsafe.vkAllocateDescriptorSets(device, &info, &set));
        return set;
    }

    public static void FreeDescriptorSets(
        VkDevice device, VkDescriptorPool pool, scoped ReadOnlySpan<VkDescriptorSet> sets)
    {
        if (sets.IsEmpty) return;
        fixed (VkDescriptorSet* data = sets) {
            Check(VkUnsafe.vkFreeDescriptorSets(device, pool, (uint)sets.Length, data));
        }
    }

    public static void UpdateDescriptorSets(
        VkDevice device,
        scoped ReadOnlySpan<VkWriteDescriptorSet> writes,
        scoped ReadOnlySpan<VkCopyDescriptorSet> copies = default)
    {
        fixed (VkWriteDescriptorSet* writeData = writes)
        fixed (VkCopyDescriptorSet* copyData = copies) {
            VkUnsafe.vkUpdateDescriptorSets(device, (uint)writes.Length, writeData, (uint)copies.Length, copyData);
        }
    }
}
