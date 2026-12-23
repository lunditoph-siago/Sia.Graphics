using Sia;

namespace Sia.WebGPU;

public static class WgpuWorldExtensions
{
    /// <summary>Transfer ownership to a new entity. The source is cleared on transfer.</summary>
    public static Entity OwnWgpu<T>(
        this World world,
        ref WgpuHandle<T> handle)
        where T : unmanaged, IWgpuReference<T>
        => OwnWgpu(world, ref handle, Wgpu.Release);

    public static Entity OwnWgpu<T>(
        this World world,
        ref WgpuHandle<T> handle,
        WgpuReleaseHandler<T> release)
        where T : unmanaged
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(release);
        if (handle.IsNull) {
            throw new ArgumentException("A null WebGPU handle cannot be owned.", nameof(handle));
        }

        var owned = Wgpu.Move(ref handle);
        return CreateWgpuEntity(world, owned, release, HList.From(new WgpuResource<T>(owned)));
    }

    public static WgpuHandle<T> GetWgpu<T>(this Entity entity)
        where T : unmanaged =>
        entity.Get<WgpuResource<T>>().Handle;

    /// <summary>Transfer ownership to an existing entity after validating the target.</summary>
    public static void AttachWgpu<T>(
        this World world,
        Entity entity,
        ref WgpuHandle<T> handle)
        where T : unmanaged, IWgpuReference<T>
        => AttachWgpu(world, entity, ref handle, Wgpu.Release);

    public static void AttachWgpu<T>(
        this World world,
        Entity entity,
        ref WgpuHandle<T> handle,
        WgpuReleaseHandler<T> release)
        where T : unmanaged
    {
        ValidateWgpuTarget(world, entity);
        ArgumentNullException.ThrowIfNull(release);
        if (handle.IsNull) {
            throw new ArgumentException("A null WebGPU handle cannot be owned.", nameof(handle));
        }
        if (entity.Contains<WgpuResource<T>>()) {
            throw new InvalidOperationException(
                $"Entity {entity.Id} already contains {typeof(T).Name}.");
        }

        var owned = Wgpu.Move(ref handle);
        WgpuResources? module = null;
        try {
            module = world.AcquireAddon<WgpuResources>();
            entity.AddMany(HList.From(new WgpuResource<T>(owned)));
            module.Own(entity, owned, release);
        }
        catch {
            try {
                if (entity.IsValid && entity.Contains<WgpuResource<T>>()
                    && entity.GetWgpu<T>() == owned
                    && (module is null || !module.Owns<T>(entity))) {
                    entity.Remove<WgpuResource<T>>();
                }
            }
            finally {
                release(ref owned);
            }
            throw;
        }
    }

    internal static void ValidateWgpuTarget(World world, Entity entity)
    {
        ArgumentNullException.ThrowIfNull(world);
        if (!entity.IsValid) {
            throw new ObjectDisposedException(nameof(entity));
        }
        if (!ReferenceEquals(entity.Host.World, world)) {
            throw new ArgumentException("The entity belongs to another world.", nameof(entity));
        }
    }

    private static Entity CreateWgpuEntity<T, TComponents>(
        World world,
        WgpuHandle<T> handle,
        WgpuReleaseHandler<T> release,
        in TComponents components)
        where T : unmanaged
        where TComponents : struct, IHList
    {
        var entity = default(Entity);
        try {
            var module = world.AcquireAddon<WgpuResources>();
            world.GetArrayHost<TComponents>().Create(components, out entity);
            module.Own(entity, handle, release);
            return entity;
        }
        catch {
            try {
                if (entity.IsValid) {
                    entity.Destroy();
                }
            }
            finally {
                release(ref handle);
            }
            throw;
        }
    }

    public static bool ReleaseWgpu<T>(this Entity entity)
        where T : unmanaged
    {
        if (!entity.IsValid || !entity.Contains<WgpuResource<T>>()) {
            return false;
        }

        entity.Remove<WgpuResource<T>>();
        return true;
    }

    public static Entity CreateWgpuInstance(this World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        var handle = Wgpu.CreateInstance();
        return world.OwnWgpu(ref handle);
    }

    public static Entity CreateWgpuInstance(
        this World world,
        in WGPUInstanceDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(world);
        var handle = Wgpu.CreateInstance(in descriptor);
        return world.OwnWgpu(ref handle);
    }

    public static Entity CreateWgpuSurface(
        this World world,
        Entity instance,
        in WGPUSurfaceDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(world);
        var handle = Wgpu.CreateSurface(instance.GetWgpu<WGPUInstance>(), in descriptor);
        return world.OwnWgpu(ref handle);
    }

    public static Entity CreateWgpuBuffer(
        this World world,
        Entity device,
        in WGPUBufferDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(world);
        var handle = Wgpu.CreateBuffer(device.GetWgpu<WGPUDevice>(), in descriptor);
        var resource = new WgpuResource<WGPUBuffer>(handle);
        var info = new WgpuBufferInfo(descriptor.Size, descriptor.Usage);
        return CreateWgpuEntity(world, handle, Wgpu.Release, HList.From(resource, info));
    }

    public static Entity CreateWgpuTexture(
        this World world,
        Entity device,
        in WGPUTextureDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(world);
        var handle = Wgpu.CreateTexture(device.GetWgpu<WGPUDevice>(), in descriptor);
        var resource = new WgpuResource<WGPUTexture>(handle);
        var info = new WgpuTextureInfo(
            descriptor.Size,
            descriptor.Dimension,
            descriptor.Format,
            descriptor.Usage,
            descriptor.MipLevelCount,
            descriptor.SampleCount);
        return CreateWgpuEntity(world, handle, Wgpu.Release, HList.From(resource, info));
    }

    public static Entity CreateWgpuTextureView(
        this World world,
        Entity texture,
        in WGPUTextureViewDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(world);
        var handle = Wgpu.CreateTextureView(texture.GetWgpu<WGPUTexture>(), in descriptor);
        return world.OwnWgpu(ref handle);
    }

    public static Entity CreateWgpuSampler(
        this World world,
        Entity device,
        in WGPUSamplerDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(world);
        var handle = Wgpu.CreateSampler(device.GetWgpu<WGPUDevice>(), in descriptor);
        return world.OwnWgpu(ref handle);
    }

    public static Entity CreateWgpuShaderModule(
        this World world,
        Entity device,
        in WGPUShaderModuleDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(world);
        var handle = Wgpu.CreateShaderModule(device.GetWgpu<WGPUDevice>(), in descriptor);
        return world.OwnWgpu(ref handle);
    }

    public static SystemChain AddWgpu(this SystemChain chain) =>
        chain
            .Add<WgpuProcessEventsSystem>()
            .Add<WgpuRequestSystem>();
}
