using Sia.RenderGraph;

namespace Sia.WebGPU;

public static class WgpuRenderGraphExecutor
{
    public static WgpuRenderGraphExports Execute(
        WgpuRenderGraphPlan plan,
        WgpuHandle<WGPUDevice> device,
        WgpuHandle<WGPUQueue> queue,
        WgpuRenderGraphBindings bindings,
        WgpuRenderGraphViewCache viewCache,
        WgpuRenderGraphExecutionScratch scratch) =>
        Execute(plan, device, queue, bindings, viewCache, scratch, resourcePool: null, out _);

    public static WgpuRenderGraphExports Execute(
        WgpuRenderGraphPlan plan,
        WgpuHandle<WGPUDevice> device,
        WgpuHandle<WGPUQueue> queue,
        WgpuRenderGraphBindings bindings,
        WgpuRenderGraphViewCache viewCache,
        WgpuRenderGraphExecutionScratch scratch,
        WgpuRenderGraphResourcePool resourcePool) =>
        Execute(plan, device, queue, bindings, viewCache, scratch, resourcePool, out _);

    public static WgpuRenderGraphExports Execute(
        WgpuRenderGraphPlan plan,
        WgpuHandle<WGPUDevice> device,
        WgpuHandle<WGPUQueue> queue,
        WgpuRenderGraphBindings bindings,
        WgpuRenderGraphViewCache viewCache,
        WgpuRenderGraphExecutionScratch scratch,
        out int physicalRenderPassCount)
        => Execute(
            plan,
            device,
            queue,
            bindings,
            viewCache,
            scratch,
            resourcePool: null,
            out physicalRenderPassCount);

    public static WgpuRenderGraphExports Execute(
        WgpuRenderGraphPlan plan,
        WgpuHandle<WGPUDevice> device,
        WgpuHandle<WGPUQueue> queue,
        WgpuRenderGraphBindings bindings,
        WgpuRenderGraphViewCache viewCache,
        WgpuRenderGraphExecutionScratch scratch,
        WgpuRenderGraphResourcePool? resourcePool,
        out int physicalRenderPassCount)
    {
        return ExecuteCore(
            plan,
            device,
            queue,
            bindings,
            viewCache,
            scratch,
            resourcePool,
            captureExports: true,
            out physicalRenderPassCount)!;
    }

    public static void ExecuteWithoutExports(
        WgpuRenderGraphPlan plan,
        WgpuHandle<WGPUDevice> device,
        WgpuHandle<WGPUQueue> queue,
        WgpuRenderGraphBindings bindings,
        WgpuRenderGraphViewCache viewCache,
        WgpuRenderGraphExecutionScratch scratch,
        out int physicalRenderPassCount)
        => ExecuteWithoutExports(
            plan,
            device,
            queue,
            bindings,
            viewCache,
            scratch,
            resourcePool: null,
            out physicalRenderPassCount);

    public static void ExecuteWithoutExports(
        WgpuRenderGraphPlan plan,
        WgpuHandle<WGPUDevice> device,
        WgpuHandle<WGPUQueue> queue,
        WgpuRenderGraphBindings bindings,
        WgpuRenderGraphViewCache viewCache,
        WgpuRenderGraphExecutionScratch scratch,
        WgpuRenderGraphResourcePool? resourcePool,
        out int physicalRenderPassCount)
    {
        _ = ExecuteCore(
            plan,
            device,
            queue,
            bindings,
            viewCache,
            scratch,
            resourcePool,
            captureExports: false,
            out physicalRenderPassCount);
    }

    internal static WgpuRenderGraphExports? ExecuteCore(
        WgpuRenderGraphPlan plan,
        WgpuHandle<WGPUDevice> device,
        WgpuHandle<WGPUQueue> queue,
        WgpuRenderGraphBindings bindings,
        WgpuRenderGraphViewCache viewCache,
        WgpuRenderGraphExecutionScratch scratch,
        WgpuRenderGraphResourcePool? resourcePool,
        bool captureExports,
        out int physicalRenderPassCount,
        IReadOnlyDictionary<RenderGraphBufferHandle, WgpuHandle<WGPUBuffer>>? readbacks = null)
    {
        physicalRenderPassCount = 0;
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(bindings);
        ArgumentNullException.ThrowIfNull(viewCache);
        ArgumentNullException.ThrowIfNull(scratch);
        if (!ReferenceEquals(plan, bindings.Plan)) {
            throw new ArgumentException(
                "The bindings were created for a different WebGPU render graph plan.",
                nameof(bindings));
        }
        if (device.IsNull) {
            throw new ArgumentException("The WebGPU device is null.", nameof(device));
        }
        if (queue.IsNull) {
            throw new ArgumentException("The WebGPU queue is null.", nameof(queue));
        }
        foreach (var pass in plan.Graph.Passes) {
            if (!bindings.TryGetHandler(pass.Handle, out var handler) || handler is null) {
                throw new InvalidOperationException($"Render graph pass '{pass.Name}' has no execution handler.");
            }
        }
        scratch.BeginExecution(device, resourcePool);
        try {
            CreateResources(bindings, scratch);
            if (plan.Graph.Passes.Count != 0)
                physicalRenderPassCount = SubmitGroups(bindings, queue, viewCache, scratch,
                    0, plan.Graph.PassGroups.Count, readbacks);

            if (!captureExports) return null;
            var exports = new WgpuRenderGraphExports(plan);
            TransferExports(plan, scratch._buffers, scratch._textures, scratch._ownedBuffers,
                scratch._ownedTextures, exports);
            return exports;
        }
        finally {
            ReleaseResources(plan, viewCache, scratch);
        }
    }

    internal static void CreateResources(WgpuRenderGraphBindings bindings, WgpuRenderGraphExecutionScratch scratch)
    {
        var pool = scratch.ResourcePool;
        pool?.BeginFrame(scratch.Device);
        CreateBuffers(bindings.Plan, scratch.Device, bindings, scratch._buffers, scratch._ownedBuffers, pool);
        CreateTextures(bindings.Plan, scratch.Device, bindings, scratch._textures, scratch._ownedTextures, pool);
    }

    internal static int SubmitGroups(
        WgpuRenderGraphBindings bindings,
        WgpuHandle<WGPUQueue> queue,
        WgpuRenderGraphViewCache viewCache,
        WgpuRenderGraphExecutionScratch scratch,
        int start,
        int end,
        IReadOnlyDictionary<RenderGraphBufferHandle, WgpuHandle<WGPUBuffer>>? readbacks = null)
    {
        var plan = bindings.Plan;
        var physicalRenderPassCount = 0;
        var commandEncoder = Wgpu.CreateCommandEncoder(scratch.Device);
        if (commandEncoder.IsNull)
            throw new InvalidOperationException("WebGPU could not create the render graph command encoder.");
        var commandBuffer = default(WgpuHandle<WGPUCommandBuffer>);
        try {
            for (var groupIndex = start; groupIndex < end; groupIndex++) {
                var group = plan.Graph.PassGroups[groupIndex];
                var groupRenderPass = scratch.GroupRenderPass;
                groupRenderPass.Reset();
                try {
                    for (var offset = 0; offset < group.Count; offset++) {
                        var pass = plan.Graph.Passes[group.StartExecutionIndex + offset];
                        if (!bindings.TryGetHandler(pass.Handle, out var handler) || handler is null)
                            throw new InvalidOperationException($"Render graph pass '{pass.Name}' has no execution handler.");

                        scratch.InvokePass(plan, pass, commandEncoder, viewCache, handler);
                    }
                }
                finally {
                    groupRenderPass.End();
                    physicalRenderPassCount += groupRenderPass.RenderPassCount;
                }
            }

            if (readbacks is { Count: > 0 }) {
                foreach (var (source, destination) in readbacks) {
                    Wgpu.CopyBufferToBuffer(commandEncoder, scratch._buffers[source], 0, destination, 0,
                        plan.Graph.GetBuffer(source).Descriptor.Size);
                }
            }

            var descriptor = WGPUCommandBufferDescriptor.Default;
            commandBuffer = Wgpu.FinishCommandEncoder(commandEncoder, in descriptor);
            if (commandBuffer.IsNull)
                throw new InvalidOperationException("WebGPU could not finish the render graph command encoder.");
            Wgpu.Submit(queue, [commandBuffer]);
            return physicalRenderPassCount;
        }
        finally {
            Wgpu.Release(ref commandBuffer);
            Wgpu.Release(ref commandEncoder);
        }
    }

    internal static void ReleaseResources(WgpuRenderGraphPlan plan,
        WgpuRenderGraphViewCache viewCache, WgpuRenderGraphExecutionScratch scratch)
    {
        try {
            for (var index = scratch._transientViews.Count - 1; index >= 0; index--) {
                var view = scratch._transientViews[index];
                Wgpu.Release(ref view);
            }
            viewCache.EndFrame();
            ReleaseBuffers(plan, scratch._buffers, scratch._ownedBuffers, scratch.ResourcePool);
            ReleaseTextures(plan, scratch._textures, scratch._ownedTextures, scratch.ResourcePool);
        }
        finally {
            scratch.EndExecution();
        }
    }

    private static void CreateBuffers(
        WgpuRenderGraphPlan plan,
        WgpuHandle<WGPUDevice> device,
        WgpuRenderGraphBindings bindings,
        Dictionary<RenderGraphBufferHandle, WgpuHandle<WGPUBuffer>> buffers,
        HashSet<RenderGraphBufferHandle> ownedBuffers,
        WgpuRenderGraphResourcePool? resourcePool)
    {
        for (var index = 0; index < plan.Buffers.Count; index++) {
            var item = plan.Buffers[index];
            var resource = item.Resource;
            if (!resource.Lifetime.IsUsed) {
                continue;
            }

            if (resource.IsImported) {
                buffers.Add(resource.Handle, bindings.GetImported(item));
                continue;
            }

            var buffer = resourcePool is null
                ? item.Create(device)
                : resourcePool.RentBuffer(device, resource.Descriptor, item.Usage);

            buffers.Add(resource.Handle, buffer);
            ownedBuffers.Add(resource.Handle);
        }
    }

    private static void CreateTextures(
        WgpuRenderGraphPlan plan,
        WgpuHandle<WGPUDevice> device,
        WgpuRenderGraphBindings bindings,
        Dictionary<RenderGraphTextureHandle, WgpuHandle<WGPUTexture>> textures,
        HashSet<RenderGraphTextureHandle> ownedTextures,
        WgpuRenderGraphResourcePool? resourcePool)
    {
        for (var index = 0; index < plan.Textures.Count; index++) {
            var item = plan.Textures[index];
            var resource = item.Resource;
            if (!resource.Lifetime.IsUsed) {
                continue;
            }

            if (resource.IsImported) {
                textures.Add(resource.Handle, bindings.GetImported(item));
                continue;
            }

            var texture = resourcePool is null
                ? item.Create(device)
                : resourcePool.RentTexture(device, item);

            textures.Add(resource.Handle, texture);
            ownedTextures.Add(resource.Handle);
        }
    }

    private static void TransferExports(
        WgpuRenderGraphPlan plan,
        Dictionary<RenderGraphBufferHandle, WgpuHandle<WGPUBuffer>> buffers,
        Dictionary<RenderGraphTextureHandle, WgpuHandle<WGPUTexture>> textures,
        HashSet<RenderGraphBufferHandle> ownedBuffers,
        HashSet<RenderGraphTextureHandle> ownedTextures,
        WgpuRenderGraphExports exports)
    {
        for (var index = 0; index < plan.Buffers.Count; index++) {
            var item = plan.Buffers[index];
            if (!item.Resource.IsExported) {
                continue;
            }
            var handle = buffers[item.Resource.Handle];
            var ownsHandle = ownedBuffers.Remove(item.Resource.Handle);
            exports.Add(item.Resource.Handle, handle, ownsHandle);
        }
        for (var index = 0; index < plan.Textures.Count; index++) {
            var item = plan.Textures[index];
            if (!item.Resource.IsExported) {
                continue;
            }
            var handle = textures[item.Resource.Handle];
            var ownsHandle = ownedTextures.Remove(item.Resource.Handle);
            exports.Add(item.Resource.Handle, handle, ownsHandle);
        }
    }

    private static void ReleaseBuffers(
        WgpuRenderGraphPlan plan,
        Dictionary<RenderGraphBufferHandle, WgpuHandle<WGPUBuffer>> buffers,
        HashSet<RenderGraphBufferHandle> ownedBuffers,
        WgpuRenderGraphResourcePool? resourcePool)
    {
        foreach (var item in plan.Buffers) {
            var resource = item.Resource;
            if (!ownedBuffers.Contains(resource.Handle)) {
                continue;
            }
            var handle = buffers[resource.Handle];
            if (resourcePool is null) {
                Wgpu.Release(ref handle);
            }
            else {
                resourcePool.ReturnBuffer(resource.Descriptor, item.Usage, handle);
            }
        }
    }

    private static void ReleaseTextures(
        WgpuRenderGraphPlan plan,
        Dictionary<RenderGraphTextureHandle, WgpuHandle<WGPUTexture>> textures,
        HashSet<RenderGraphTextureHandle> ownedTextures,
        WgpuRenderGraphResourcePool? resourcePool)
    {
        foreach (var item in plan.Textures) {
            var resource = item.Resource;
            if (!ownedTextures.Contains(resource.Handle)) {
                continue;
            }
            var handle = textures[resource.Handle];
            if (resourcePool is null) {
                Wgpu.Release(ref handle);
            }
            else {
                resourcePool.ReturnTexture(
                    resource.Descriptor,
                    item.Dimension,
                    item.Format,
                    item.Usage,
                    handle);
            }
        }
    }
}
