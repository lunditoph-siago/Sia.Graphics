namespace Sia.RenderGraph;

public static partial class RenderGraphCompiler
{
    public static CompiledRenderGraph Compile(RenderGraphDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);

        var dependencies = BuildDependencies(definition, out var order, out var orderOnly);
        return Compile(definition, dependencies, order, orderOnly, compute: false);
    }

    internal static CompiledRenderGraph Compile(
        RenderGraphDefinition definition, HashSet<int>[] dependencies, int[] topologicalOrder,
        HashSet<int>?[]? orderOnly, bool compute = true)
    {
        var livePasses = FindLivePasses(definition, dependencies);
        // History adds only forward edges in this order.
        var executionOrder = topologicalOrder.Where(index => livePasses[index]).ToArray();
        var executionIndices = new int[definition.PassCount];
        Array.Fill(executionIndices, -1);
        for (var index = 0; index < executionOrder.Length; index++) {
            executionIndices[executionOrder[index]] = index;
        }

        var bufferUsage = BuildBufferUsage(definition, livePasses);
        var clears = compute ? InitialBufferClears(definition, executionOrder, bufferUsage) : [];
        var textureUsage = BuildTextureUsage(definition, livePasses);
        ValidateImportedUsage(definition, bufferUsage, textureUsage);

        var bufferLifetimes = BuildBufferLifetimes(definition, executionOrder);
        var textureLifetimes = BuildTextureLifetimes(definition, executionOrder);

        var passes = BuildCompiledPasses(definition, dependencies, orderOnly, executionOrder, executionIndices);
        var buffers = BuildCompiledBuffers(definition, bufferUsage, bufferLifetimes);
        var textures = BuildCompiledTextures(definition, textureUsage, textureLifetimes);
        var passGroups = BuildPassGroups(passes, textures);
        var passStatuses = BuildPassStatuses(definition, livePasses);

        return new CompiledRenderGraph(
            definition.GraphId,
            definition.PassGraphId,
            buffers,
            clears,
            textures,
            passes,
            passGroups,
            passStatuses,
            ComputeStructureHash(definition, compute ? executionOrder : null),
            definition.PassCount);
    }

    private static ComputeBinding[] InitialBufferClears(
        RenderGraphDefinition definition, int[] order, RenderGraphBufferUsage[] usage)
    {
        var covered = new List<RenderGraphBufferRange>?[definition.BufferCount];
        List<ComputeBinding>? clears = null;
        foreach (var index in order) {
            foreach (ref readonly var use in definition.Passes[index].Buffers.AsSpan()) {
                if (definition.Buffers[use.BufferIndex].IsImported) continue;
                // A dispatch can run zero workgroups or write only part of its range.
                if (Reads(use.Access))
                    Require(use.BufferIndex, use.Range);
                else if (use.Usage == RenderGraphBufferUsage.CopyDestination)
                    BufferHistory.AddInitializedBufferRange(covered[use.BufferIndex] ??= [], use.Range);
            }
        }
        for (var i = 0; i < definition.BufferCount; i++) {
            ref readonly var buffer = ref definition.Buffers[i];
            if (buffer.IsExported && !buffer.IsImported)
                Require(i, new(0, buffer.Descriptor.Size));
        }
        return clears?.ToArray() ?? [];

        void Require(int index, RenderGraphBufferRange range)
        {
            var ranges = covered[index] ??= [];
            if (BufferHistory.IsBufferCovered(ranges, range)) return;
            var start = range.Offset;
            var end = start + range.Size;
            var handle = new RenderGraphBufferHandle(definition.GraphId, index);
            for (var i = FirstEndingAtOrAfter(ranges, start); i < ranges.Count; i++) {
                var part = ranges[i];
                if (part.Offset >= end) break;
                if (part.Offset > start) (clears ??= []).Add(new(handle, new(start, part.Offset - start)));
                start = Math.Max(start, part.Offset + part.Size);
                if (start >= end) break;
            }
            if (start < end) (clears ??= []).Add(new(handle, new(start, end - start)));
            usage[index] |= RenderGraphBufferUsage.CopyDestination;
            BufferHistory.AddInitializedBufferRange(ranges, range);
        }
    }

    private static RenderGraphPassStatus[] BuildPassStatuses(
        RenderGraphDefinition definition,
        bool[] livePasses)
    {
        var result = definition.PassCount == 0 ? [] : new RenderGraphPassStatus[definition.PassCount];
        for (var index = 0; index < result.Length; ++index) {
            var pass = definition.Passes[index];
            result[index] = new(new(definition.PassGraphId, index), pass.Name, pass.Kind,
                livePasses[index], pass.HasSideEffects);
        }
        return result;
    }

    private static RenderGraphBufferUsage[] BuildBufferUsage(
        RenderGraphDefinition definition,
        bool[] livePasses)
    {
        var usage = definition.BufferCount == 0 ? [] : new RenderGraphBufferUsage[definition.BufferCount];
        for (var index = 0; index < usage.Length; ++index) {
            ref readonly var resource = ref definition.Buffers[index];
            usage[index] = resource.Descriptor.Usage | resource.ExportUsage;
        }
        for (var passIndex = 0; passIndex < definition.PassCount; passIndex++) {
            if (!livePasses[passIndex]) {
                continue;
            }
            var pass = definition.Passes[passIndex];
            foreach (var use in pass.Buffers) {
                usage[use.BufferIndex] |= use.Usage;
            }
        }

        return usage;
    }

    private static RenderGraphTextureUsage[] BuildTextureUsage(
        RenderGraphDefinition definition,
        bool[] livePasses)
    {
        var usage = definition.TextureCount == 0 ? [] : new RenderGraphTextureUsage[definition.TextureCount];
        for (var index = 0; index < usage.Length; ++index) {
            ref readonly var resource = ref definition.Textures[index];
            usage[index] = resource.Descriptor.Usage | resource.ExportUsage;
        }
        for (var passIndex = 0; passIndex < definition.PassCount; passIndex++) {
            if (!livePasses[passIndex]) {
                continue;
            }
            var pass = definition.Passes[passIndex];
            foreach (var use in pass.Textures) {
                usage[use.TextureIndex] |= use.Usage;
            }
        }

        return usage;
    }

    private static void ValidateImportedUsage(
        RenderGraphDefinition definition,
        RenderGraphBufferUsage[] bufferUsage,
        RenderGraphTextureUsage[] textureUsage)
    {
        for (var index = 0; index < definition.BufferCount; index++) {
            ref readonly var resource = ref definition.Buffers[index];
            if (resource.IsImported &&
                (resource.Descriptor.Usage & bufferUsage[index]) != bufferUsage[index]) {
                throw new RenderGraphCompilationException(
                    $"Imported buffer '{resource.Descriptor.Name}' does not declare all required usage flags.");
            }
        }

        for (var index = 0; index < definition.TextureCount; index++) {
            ref readonly var resource = ref definition.Textures[index];
            if (resource.IsImported &&
                (resource.Descriptor.Usage & textureUsage[index]) != textureUsage[index]) {
                throw new RenderGraphCompilationException(
                    $"Imported texture '{resource.Descriptor.Name}' does not declare all required usage flags.");
            }
        }
    }

    private static CompiledRenderGraphBuffer[] BuildCompiledBuffers(
        RenderGraphDefinition definition,
        RenderGraphBufferUsage[] usage,
        RenderGraphResourceLifetime[] lifetimes)
    {
        var result = definition.BufferCount == 0 ? [] : new CompiledRenderGraphBuffer[definition.BufferCount];
        for (var index = 0; index < result.Length; ++index) {
            ref readonly var resource = ref definition.Buffers[index];
            result[index] = new(new(definition.GraphId, index), resource.Descriptor,
                usage[index], lifetimes[index], resource.IsImported, resource.IsExported);
        }
        return result;
    }

    private static CompiledRenderGraphTexture[] BuildCompiledTextures(
        RenderGraphDefinition definition,
        RenderGraphTextureUsage[] usage,
        RenderGraphResourceLifetime[] lifetimes)
    {
        var result = definition.TextureCount == 0 ? [] : new CompiledRenderGraphTexture[definition.TextureCount];
        for (var index = 0; index < result.Length; ++index) {
            ref readonly var resource = ref definition.Textures[index];
            result[index] = new(new(definition.GraphId, index), resource.Descriptor,
                usage[index], lifetimes[index], resource.IsImported, resource.IsExported);
        }
        return result;
    }

    private static CompiledRenderGraphPass[] BuildCompiledPasses(
        RenderGraphDefinition definition,
        HashSet<int>[] dependencies,
        HashSet<int>?[]? orderOnly,
        int[] executionOrder,
        int[] executionIndices)
    {
        if (executionOrder.Length == 0) return [];

        var result = new CompiledRenderGraphPass[executionOrder.Length];
        Comparison<RenderGraphPassHandle>? compare = null;
        for (var executionIndex = 0;
            executionIndex < executionOrder.Length;
            executionIndex++) {
            var passIndex = executionOrder[executionIndex];
            var pass = definition.Passes[passIndex];
            var sources = dependencies[passIndex];
            // Preserve ordering with surviving readers without keeping dead readers alive.
            if (orderOnly?[passIndex] is { Count: > 0 } readers) {
                sources = [.. sources];
                foreach (var reader in readers) {
                    if (executionIndices[reader] >= 0) sources.Add(reader);
                }
            }
            var passDependencies = sources.Count == 0 ? [] : new RenderGraphPassHandle[sources.Count];
            var next = 0;
            foreach (var source in sources) {
                passDependencies[next++] = new RenderGraphPassHandle(definition.PassGraphId, source);
            }
            if (passDependencies.Length > 1) {
                compare ??= (a, b) => executionIndices[a.Index].CompareTo(executionIndices[b.Index]);
                Array.Sort(passDependencies, compare);
            }

            var buffers = pass.Buffers.Length == 0 ? [] : new RenderGraphBufferAccess[pass.Buffers.Length];
            for (var i = 0; i < buffers.Length; ++i) {
                ref readonly var use = ref pass.Buffers[i];
                buffers[i] = new(new(definition.GraphId, use.BufferIndex), use.Access, use.Usage, use.Range);
            }
            var textures = pass.Textures.Length == 0 ? [] : new RenderGraphTextureAccess[pass.Textures.Length];
            for (var i = 0; i < textures.Length; ++i) {
                ref readonly var use = ref pass.Textures[i];
                textures[i] = new(new(definition.GraphId, use.TextureIndex), use.Access, use.Usage, use.Subresources) {
                    Store = use.Store
                };
            }

            result[executionIndex] = new CompiledRenderGraphPass(
                new RenderGraphPassHandle(definition.PassGraphId, passIndex),
                pass.Name,
                pass.Kind,
                passIndex,
                executionIndex,
                passDependencies,
                buffers,
                textures);
        }

        return result;
    }
}
