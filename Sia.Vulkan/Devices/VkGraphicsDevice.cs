using Sia.Graphics;
using Sia.Shader.Layout;

namespace Sia.Vulkan;

/// <summary>Borrowed handles. The graphics buffer owner controls both lifetimes.</summary>
public readonly record struct VkBufferAllocation(VkBuffer Buffer, VkDeviceMemory Memory);

/// <summary>Borrowed optimal-tiled image. Automatic bindings use the general layout.</summary>
public readonly record struct VkTextureAllocation(VkImage Image, VkDeviceMemory Memory, VkFormat Format);

/// <summary>A single ordered graphics and compute queue with fenced submissions and coherent mapped transfers.</summary>
public sealed partial class VkGraphicsDevice : GraphicsDevice<VkBufferAllocation, VkCommandBuffer, VkTextureAllocation>
{
    private readonly VkInstance _instance;
    private readonly uint _family;
    private readonly Type? _surfaceKind;
    private readonly VkQueue _queue;
    private readonly VkCommandPool _pool;
    private readonly VkPhysicalDeviceMemoryProperties _memory;
    private readonly VkPhysicalDeviceLimits _limits;
    private readonly uint _spirvVersion;
    private readonly HashSet<VkImage> _initializedImages = [];
    private readonly HashSet<VkImage> _pendingImages = [];
    private bool _lost;

    /// <summary>Borrowed for capability queries while this device is alive.</summary>
    public VkPhysicalDevice PhysicalDevice { get; }

    /// <summary>Borrowed for pipeline creation. Destroy native dependents before disposing this device.</summary>
    public VkDevice Device { get; }

    public override Limits Limits { get; }
    public override ShaderLimits ShaderLimits { get; }
    public override bool IsLost => _lost;

    private VkGraphicsDevice(VkInstance instance, VkPhysicalDevice physicalDevice, VkDevice device,
        uint family, Type? surfaceKind)
    {
        _instance = instance;
        _family = family;
        _surfaceKind = surfaceKind;
        PhysicalDevice = physicalDevice;
        Device = device;
        _memory = Vk.GetPhysicalDeviceMemoryProperties(physicalDevice);
        var properties = Vk.GetPhysicalDeviceProperties(physicalDevice);
        var limits = _limits = properties.Limits;
        ShaderLimits = new() {
            MaxStorageBuffersPerShaderStage = checked((int)limits.MaxPerStageDescriptorStorageBuffers),
            MaxUniformBuffersPerShaderStage = checked((int)limits.MaxPerStageDescriptorUniformBuffers),
            MaxStorageBufferBindingSize = limits.MaxStorageBufferRange,
            MaxUniformBufferBindingSize = limits.MaxUniformBufferRange
        };
        _spirvVersion = Math.Min(Vk.EnumerateInstanceVersion(), properties.ApiVersion) switch {
            >= (1u << 22 | 3u << 12) => 0x10600,
            >= (1u << 22 | 2u << 12) => 0x10500,
            >= (1u << 22 | 1u << 12) => 0x10300,
            _ => 0x10000
        };
        Limits = new(limits.MaxStorageBufferRange,
            checked((uint)limits.MinStorageBufferOffsetAlignment),
            checked((uint)limits.MinUniformBufferOffsetAlignment),
            limits.MaxComputeWorkGroupCount[0],
            limits.MaxComputeWorkGroupCount[1],
            limits.MaxComputeWorkGroupCount[2]);
        _queue = Vk.GetDeviceQueue(device, family);
        _pool = Vk.CreateCommandPool(device, family, VkCommandPoolCreateFlags.VK_COMMAND_POOL_CREATE_RESET_COMMAND_BUFFER_BIT);
    }

    public static VkGraphicsDevice Create() => Create(null, out _);

    private static VkGraphicsDevice Create(SurfaceSource? source, out ISurface? surface)
    {
        const VkQueueFlags required = VkQueueFlags.VK_QUEUE_GRAPHICS_BIT | VkQueueFlags.VK_QUEUE_COMPUTE_BIT;
        var instance = CreateInstance(source);
        VkDevice device = default;
        VkSurfaceKHR handle = default;
        VkGraphicsDevice? owner = null;
        surface = null;
        try {
            if (source != null) handle = CreateSurfaceHandle(instance, source);
            foreach (var physical in Vk.EnumeratePhysicalDevices(instance)) {
                if (source != null && !HasSwapchain(physical)) continue;
                var families = Vk.GetQueueFamilyProperties(physical);
                for (var i = 0; i < families.Length; ++i) {
                    if ((families[i].QueueFlags & required) != required) continue;
                    if (source != null && !CanPresent(physical, (uint)i, handle)) continue;

                    var supported = Vk.GetPhysicalDeviceFeatures(physical);
                    device = Vk.CreateDevice(physical, (uint)i, new VkPhysicalDeviceFeatures {
                        RobustBufferAccess = supported.RobustBufferAccess,
                        VertexPipelineStoresAndAtomics = supported.VertexPipelineStoresAndAtomics,
                        FragmentStoresAndAtomics = supported.FragmentStoresAndAtomics
                    }, source != null);
                    owner = new(instance, physical, device, (uint)i, source?.GetType());
                    if (source != null) surface = AttachSurface(new VulkanSurface(owner, handle));
                    return owner;
                }
            }
            if (source != null) throw new NotSupportedException("No Vulkan graphics and compute queue can present to this surface.");
            throw new NotSupportedException("No Vulkan queue supports both graphics and compute.");
        }
        catch {
            if (owner != null) Vk.DestroyCommandPool(device, owner._pool);
            if (handle != default) Vk.DestroySurface(instance, handle);
            if (device != default) Vk.DestroyDevice(device);
            Vk.DestroyInstance(instance);
            throw;
        }
    }

    protected override VkBufferAllocation CreateBufferCore(in BufferDesc desc)
    {
        var usage = default(VkBufferUsageFlags);
        if ((desc.Usage & BufferUsage.Storage) != 0)
            usage |= VkBufferUsageFlags.VK_BUFFER_USAGE_STORAGE_BUFFER_BIT;
        if ((desc.Usage & BufferUsage.Indirect) != 0)
            usage |= VkBufferUsageFlags.VK_BUFFER_USAGE_INDIRECT_BUFFER_BIT;
        if ((desc.Usage & BufferUsage.CopySrc) != 0)
            usage |= VkBufferUsageFlags.VK_BUFFER_USAGE_TRANSFER_SRC_BIT;
        if ((desc.Usage & BufferUsage.CopyDst) != 0)
            usage |= VkBufferUsageFlags.VK_BUFFER_USAGE_TRANSFER_DST_BIT;

        return AllocateBuffer(desc.ByteLength, usage);
    }

    private VkBufferAllocation AllocateBuffer(ulong size, VkBufferUsageFlags usage)
    {
        var buffer = Vk.CreateBuffer(Device, size, usage);
        VkDeviceMemory memory = default;
        try {
            var requirements = Vk.GetBufferMemoryRequirements(Device, buffer);
            const VkMemoryPropertyFlags coherent = VkMemoryPropertyFlags.VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT
                | VkMemoryPropertyFlags.VK_MEMORY_PROPERTY_HOST_COHERENT_BIT;
            if (!Vk.TryFindMemoryType(in _memory, requirements.MemoryTypeBits, coherent, out var index))
                throw new NotSupportedException("The Vulkan buffer requires host-visible coherent memory.");
            memory = Vk.AllocateMemory(Device, requirements.Size, index);
            Vk.BindBufferMemory(Device, buffer, memory);
            return new(buffer, memory);
        }
        catch {
            Vk.DestroyBuffer(Device, buffer);
            if (memory != default) Vk.FreeMemory(Device, memory);
            throw;
        }
    }

    protected override void DestroyBufferCore(VkBufferAllocation buffer)
    {
        Vk.DestroyBuffer(Device, buffer.Buffer);
        Vk.FreeMemory(Device, buffer.Memory);
    }

    private static VkFormat ImageFormat(Format format)
        => format switch {
            Format.Rgba8Unorm => VkFormat.VK_FORMAT_R8G8B8A8_UNORM,
            Format.Bgra8Unorm => VkFormat.VK_FORMAT_B8G8R8A8_UNORM,
            Format.Rgba16Float => VkFormat.VK_FORMAT_R16G16B16A16_SFLOAT,
            Format.Depth32Float => VkFormat.VK_FORMAT_D32_SFLOAT,
            _ => throw new ArgumentOutOfRangeException(nameof(format))
        };

    private static VkImageUsageFlags ImageUsage(Format format, TextureUsage usage)
    {
        var flags = default(VkImageUsageFlags);
        if ((usage & TextureUsage.CopySrc) != 0)
            flags |= VkImageUsageFlags.VK_IMAGE_USAGE_TRANSFER_SRC_BIT;
        if ((usage & TextureUsage.CopyDst) != 0)
            flags |= VkImageUsageFlags.VK_IMAGE_USAGE_TRANSFER_DST_BIT;
        if ((usage & TextureUsage.Sampled) != 0)
            flags |= VkImageUsageFlags.VK_IMAGE_USAGE_SAMPLED_BIT;
        if ((usage & TextureUsage.Attachment) != 0)
            flags |= format == Format.Depth32Float
                ? VkImageUsageFlags.VK_IMAGE_USAGE_DEPTH_STENCIL_ATTACHMENT_BIT
                : VkImageUsageFlags.VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT;
        return flags;
    }

    protected override VkTextureAllocation CreateTextureCore(in TextureDesc desc)
    {
        var format = ImageFormat(desc.Format);
        var info = new VkImageCreateInfo {
            SType = VkStructureType.VK_STRUCTURE_TYPE_IMAGE_CREATE_INFO,
            ImageType = VkImageType.VK_IMAGE_TYPE_2D,
            Format = format,
            Extent = new() { Width = desc.Width, Height = desc.Height, Depth = 1 },
            MipLevels = desc.Mips,
            ArrayLayers = desc.Layers,
            Samples = VkSampleCountFlagBits.VK_SAMPLE_COUNT_1_BIT,
            Tiling = VkImageTiling.VK_IMAGE_TILING_OPTIMAL,
            Usage = ImageUsage(desc.Format, desc.Usage),
            SharingMode = VkSharingMode.VK_SHARING_MODE_EXCLUSIVE,
            InitialLayout = VkImageLayout.VK_IMAGE_LAYOUT_UNDEFINED
        };
        var result = Vk.GetPhysicalDeviceImageFormatProperties(PhysicalDevice, in info, out var limits);
        if (result == VkResult.VK_ERROR_FORMAT_NOT_SUPPORTED)
            throw new NotSupportedException("The selected Vulkan image format does not support this usage.");
        Vk.Check(result);
        if ((limits.SampleCounts & VkSampleCountFlags.VK_SAMPLE_COUNT_1_BIT) == 0)
            throw new NotSupportedException("The selected Vulkan image format requires multisampling.");
        if (desc.Width > limits.MaxExtent.Width || desc.Height > limits.MaxExtent.Height ||
            desc.Layers > limits.MaxArrayLayers || desc.Mips > limits.MaxMipLevels)
            throw new ArgumentOutOfRangeException(nameof(desc), "Texture exceeds the selected Vulkan format limits.");

        var image = Vk.CreateImage(Device, in info);
        VkDeviceMemory memory = default;
        try {
            var requirements = Vk.GetImageMemoryRequirements(Device, image);
            if (!Vk.TryFindMemoryType(in _memory, requirements.MemoryTypeBits,
                VkMemoryPropertyFlags.VK_MEMORY_PROPERTY_DEVICE_LOCAL_BIT, out var index))
                throw new NotSupportedException("The Vulkan image requires device-local memory.");
            memory = Vk.AllocateMemory(Device, requirements.Size, index);
            Vk.BindImageMemory(Device, image, memory);
            return new(image, memory, format);
        }
        catch {
            Vk.DestroyImage(Device, image);
            if (memory != default) Vk.FreeMemory(Device, memory);
            throw;
        }
    }

    protected override void DestroyTextureCore(VkTextureAllocation texture)
    {
        _initializedImages.Remove(texture.Image);
        Vk.DestroyImage(Device, texture.Image);
        Vk.FreeMemory(Device, texture.Memory);
    }

    protected override void UploadCore(VkBufferAllocation buffer, ulong byteOffset, scoped ReadOnlySpan<byte> data)
    {
        // A host write is outside the queue and must not race an earlier device read.
        Drain();
        var mapped = Vk.MapMemory<byte>(Device, buffer.Memory, data.Length, byteOffset);
        try {
            data.CopyTo(mapped);
        }
        finally {
            Vk.UnmapMemory(Device, buffer.Memory);
        }
    }

    protected override ValueTask ReadCoreAsync<T>(
        VkBufferAllocation buffer, ulong byteOffset, Memory<T> data, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var mapped = Vk.MapMemory<T>(Device, buffer.Memory, data.Length, byteOffset);
        try {
            mapped.CopyTo(data.Span);
        }
        finally {
            Vk.UnmapMemory(Device, buffer.Memory);
        }
        return ValueTask.CompletedTask;
    }

    // The binder may begin a render pass. Synchronize before entering it.
    // ALL_COMMANDS and MEMORY_READ also cover indirect reads of shader-written grids.
    protected override void PrepareCore(VkCommandBuffer commands)
        => Synchronize(commands, VkPipelineStageFlags.VK_PIPELINE_STAGE_ALL_COMMANDS_BIT,
            VkAccessFlags.VK_ACCESS_MEMORY_READ_BIT | VkAccessFlags.VK_ACCESS_MEMORY_WRITE_BIT);

    private static void Synchronize(VkCommandBuffer commands, VkPipelineStageFlags stages, VkAccessFlags access)
    {
        var barrier = new VkMemoryBarrier {
            SType = VkStructureType.VK_STRUCTURE_TYPE_MEMORY_BARRIER,
            SrcAccessMask = VkAccessFlags.VK_ACCESS_MEMORY_WRITE_BIT,
            DstAccessMask = access
        };
        Vk.PipelineBarrier(commands, VkPipelineStageFlags.VK_PIPELINE_STAGE_ALL_COMMANDS_BIT, stages, [barrier]);
    }

    protected override void UploadCore(VkCommandBuffer commands, VkBufferAllocation destination,
        ulong byteOffset, scoped ReadOnlySpan<byte> data)
    {
        // The frame fence protects staging. Order the overwrite after earlier GPU reads.
        // PrepareCore on the next dispatch/draw/copy makes transfer writes visible.
        var source = Recording.Bindings.Stage(data);
        Synchronize(commands, VkPipelineStageFlags.VK_PIPELINE_STAGE_TRANSFER_BIT, VkAccessFlags.VK_ACCESS_TRANSFER_WRITE_BIT);
        Vk.CopyBuffer(commands, source.Buffer, destination.Buffer, source.Range, source.Offset, byteOffset);
    }

    protected override void CopyCore(
        VkCommandBuffer commands,
        VkBufferAllocation source,
        VkBufferAllocation destination,
        ulong byteCount,
        ulong sourceByteOffset,
        ulong destinationByteOffset,
        BufferUsage destinationUsage)
    {
        PrepareCore(commands);
        Vk.CopyBuffer(commands, source.Buffer, destination.Buffer, byteCount, sourceByteOffset, destinationByteOffset);
    }

    protected override void DispatchCore(VkCommandBuffer commands, Grid groups)
        => Vk.Dispatch(commands, groups);

    protected override void DispatchIndirectCore(VkCommandBuffer commands, VkBufferAllocation groups, ulong byteOffset)
        => Vk.DispatchIndirect(commands, groups.Buffer, byteOffset);

    protected override void DrawCore(VkCommandBuffer commands, DrawRange draw)
        => Vk.Draw(commands, draw.VertexCount, draw.InstanceCount, draw.FirstVertex, draw.FirstInstance);

    protected override void DisposeCore()
    {
        foreach (var frame in _frames) frame?.Dispose();
        Vk.DestroyCommandPool(Device, _pool);
        Vk.DestroyDevice(Device);
        Vk.DestroyInstance(_instance);
    }
}
