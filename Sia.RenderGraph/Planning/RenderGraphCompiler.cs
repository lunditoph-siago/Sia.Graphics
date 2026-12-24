namespace Sia.RenderGraph;

public static partial class RenderGraphCompiler
{
    public static CompiledRenderGraph Compile(RenderGraphDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);

        return Compile(definition, BuildDependencies(definition), null);
    }

    internal static CompiledRenderGraph Compile(
        RenderGraphDefinition definition, HashSet<int>[] dependencies, int[]? topologicalOrder)
    {
        var livePasses = FindLivePasses(definition, dependencies);
        var executionOrder = topologicalOrder is null
            ? SortPasses(definition, dependencies, livePasses)
            : topologicalOrder.Where(index => livePasses[index]).ToArray();
        var executionIndices = new int[definition.PassCount];
        Array.Fill(executionIndices, -1);
        for (var index = 0; index < executionOrder.Length; index++) {
            executionIndices[executionOrder[index]] = index;
        }

        var bufferUsage = BuildBufferUsage(definition, livePasses);
        var textureUsage = BuildTextureUsage(definition, livePasses);
        ValidateImportedUsage(definition, bufferUsage, textureUsage);
        var bufferLifetimes = BuildBufferLifetimes(definition, executionOrder);
        var textureLifetimes = BuildTextureLifetimes(definition, executionOrder);
        var passes = BuildCompiledPasses(
            definition,
            dependencies,
            executionOrder,
            executionIndices);
        var buffers = BuildCompiledBuffers(
            definition,
            bufferUsage,
            bufferLifetimes);
        var textures = BuildCompiledTextures(
            definition,
            textureUsage,
            textureLifetimes);
        var passGroups = BuildPassGroups(passes, textures);
        var passStatuses = BuildPassStatuses(definition, livePasses);

        return new CompiledRenderGraph(
            definition.GraphId,
            definition.PassGraphId,
            buffers,
            textures,
            passes,
            passGroups,
            passStatuses,
            RenderGraphStructureHasher.Compute(definition, topologicalOrder is null ? null : executionOrder),
            definition.PassCount);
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
