using System.Runtime.InteropServices;

namespace Sia.RenderGraph;

public static partial class RenderGraphCompiler
{
    private static HashSet<int>[] BuildDependencies(
        RenderGraphDefinition definition)
    {
        if (definition.PassCount == 0) {
            return [];
        }

        var dependencies = new HashSet<int>[definition.PassCount];
        for (var passIndex = 0; passIndex < definition.PassCount; passIndex++) {
            dependencies[passIndex] = [.. definition.Passes[passIndex].Dependencies];
        }

        var bufferHistory = new BufferHistory[definition.BufferCount];
        var textureReaders = new List<TextureHistory>?[definition.TextureCount];
        var textureWriters = new List<TextureHistory>?[definition.TextureCount];
        var initializedTextures = CreateLists<RenderGraphTextureSubresourceRange>(
            definition.TextureCount);

        var declaredOrder = SortPasses(
            definition, dependencies, Enumerable.Repeat(true, definition.PassCount).ToArray());
        foreach (var passIndex in declaredOrder) {
            var pass = definition.Passes[passIndex];
            var passDependencies = dependencies[passIndex];
            ValidateReads(
                definition,
                pass,
                bufferHistory,
                initializedTextures);

            foreach (ref readonly var use in pass.Buffers.AsSpan()) {
                bufferHistory[use.BufferIndex].Record(
                    definition.Buffers[use.BufferIndex], use, passIndex, passDependencies);
            }

            foreach (var use in pass.Textures) {
                var format = definition.Textures[use.TextureIndex].Descriptor.Format;
                var readers = textureReaders[use.TextureIndex];
                var writers = textureWriters[use.TextureIndex];
                if (writers is not null) {
                    AddTextureDependencies(passDependencies, passIndex,
                        CollectionsMarshal.AsSpan(writers), format, use.Subresources);
                }
                if (Writes(use.Access)) {
                    if (readers is not null) {
                        AddTextureDependencies(passDependencies, passIndex,
                            CollectionsMarshal.AsSpan(readers), format, use.Subresources);
                    }
                    RemoveMatchingTextureHistory(readers, use.Subresources);
                    RemoveMatchingTextureHistory(writers, use.Subresources);
                    AddInitializedTextureRange(initializedTextures[use.TextureIndex], use.Subresources);
                }

                var history = Writes(use.Access) ? textureWriters : textureReaders;
                (history[use.TextureIndex] ??= []).Add(new TextureHistory(passIndex, use.Subresources));
            }
        }

        return dependencies;

        static void ValidateReads(
            RenderGraphDefinition definition,
            RenderGraphPassDefinition pass,
            BufferHistory[] bufferHistory,
            List<RenderGraphTextureSubresourceRange>[] initializedTextures)
        {
            foreach (ref readonly var use in pass.Buffers.AsSpan()) {
                bufferHistory[use.BufferIndex].ValidateRead(definition.Buffers[use.BufferIndex], use, pass.Name);
            }

            foreach (var use in pass.Textures) {
                if (!Reads(use.Access)) {
                    continue;
                }
                var resource = definition.Textures[use.TextureIndex];
                if (!resource.IsImported &&
                    !IsTextureCovered(
                        resource.Descriptor.Format,
                        initializedTextures[use.TextureIndex],
                        use.Subresources)) {
                    throw new RenderGraphCompilationException(
                        $"Pass '{pass.Name}' reads uninitialized subresources of " +
                        $"transient texture '{resource.Descriptor.Name}'.");
                }
            }
        }

        static bool IsTextureCovered(
            RenderGraphTextureFormat format,
            List<RenderGraphTextureSubresourceRange> initialized,
            RenderGraphTextureSubresourceRange requested)
        {
            var availableAspects = RenderGraphValidation.GetFormatAspects(format);
            var requestedAspects = RenderGraphValidation.GetRequestedAspects(
                availableAspects,
                requested.Aspect);
            var mipEnd = requested.BaseMipLevel + requested.MipLevelCount;
            var layerEnd = requested.BaseArrayLayer + requested.ArrayLayerCount;

            foreach (var range in initialized) {
                if (range.BaseMipLevel <= requested.BaseMipLevel &&
                    range.BaseMipLevel + range.MipLevelCount >= mipEnd &&
                    range.BaseArrayLayer <= requested.BaseArrayLayer &&
                    range.BaseArrayLayer + range.ArrayLayerCount >= layerEnd &&
                    (RenderGraphValidation.GetRequestedAspects(availableAspects, range.Aspect) &
                        requestedAspects) == requestedAspects) {
                    return true;
                }
            }

            for (var mip = requested.BaseMipLevel; mip < mipEnd; mip++) {
                for (var layer = requested.BaseArrayLayer; layer < layerEnd; layer++) {
                    var coveredAspects = RenderGraphFormatAspects.None;
                    foreach (var range in initialized) {
                        if (mip >= range.BaseMipLevel &&
                            mip < range.BaseMipLevel + range.MipLevelCount &&
                            layer >= range.BaseArrayLayer &&
                            layer < range.BaseArrayLayer + range.ArrayLayerCount) {
                            coveredAspects |= RenderGraphValidation.GetRequestedAspects(
                                availableAspects, range.Aspect);
                            if ((coveredAspects & requestedAspects) == requestedAspects) {
                                break;
                            }
                        }
                    }
                    if ((coveredAspects & requestedAspects) != requestedAspects) {
                        return false;
                    }
                }
            }

            return true;
        }

        static void AddInitializedTextureRange(
            List<RenderGraphTextureSubresourceRange> initialized,
            RenderGraphTextureSubresourceRange range)
        {
            for (var index = initialized.Count - 1; index >= 0; index--) {
                var previous = initialized[index];
                if (previous.Aspect != range.Aspect ||
                    previous.BaseMipLevel != range.BaseMipLevel ||
                    previous.MipLevelCount != range.MipLevelCount ||
                    previous.BaseArrayLayer > range.BaseArrayLayer + range.ArrayLayerCount ||
                    range.BaseArrayLayer > previous.BaseArrayLayer + previous.ArrayLayerCount) {
                    continue;
                }

                var firstLayer = Math.Min(previous.BaseArrayLayer, range.BaseArrayLayer);
                var layerEnd = Math.Max(
                    previous.BaseArrayLayer + previous.ArrayLayerCount,
                    range.BaseArrayLayer + range.ArrayLayerCount);
                range = range with {
                    BaseArrayLayer = firstLayer,
                    ArrayLayerCount = layerEnd - firstLayer
                };
                initialized.RemoveAt(index);
            }
            initialized.Add(range);
        }

        static void AddTextureDependencies(
            HashSet<int> dependencies,
            int passIndex,
            ReadOnlySpan<TextureHistory> history,
            RenderGraphTextureFormat format,
            RenderGraphTextureSubresourceRange subresources)
        {
            foreach (var previous in history) {
                if (RenderGraphValidation.Overlaps(format, subresources, previous.Subresources) &&
                    previous.PassIndex != passIndex) {
                    dependencies.Add(previous.PassIndex);
                }
            }
        }

        static void RemoveMatchingTextureHistory(
            List<TextureHistory>? history,
            RenderGraphTextureSubresourceRange subresources)
        {
            if (history is null) {
                return;
            }
            for (var index = history.Count - 1; index >= 0; index--) {
                if (history[index].Subresources == subresources) {
                    history.RemoveAt(index);
                }
            }
        }
    }

    private static bool Reads(RenderGraphAccess access) =>
        access is RenderGraphAccess.Read or RenderGraphAccess.ReadWrite;

    private static bool Writes(RenderGraphAccess access) =>
        access is RenderGraphAccess.Write or RenderGraphAccess.ReadWrite;

    internal struct BufferHistory
    {
        private List<Access>? _readers;
        private List<Access>? _writers;
        private List<RenderGraphBufferRange>? _initialized;

        public readonly void Reset()
        {
            _readers?.Clear();
            _writers?.Clear();
            _initialized?.Clear();
        }

        public readonly void ValidateRead(
            in RenderGraphBufferDefinition buffer, in RenderGraphBufferUse use, string name)
        {
            if (Reads(use.Access) && !buffer.IsImported &&
                (_initialized is null || !IsBufferCovered(_initialized, use.Range))) {
                throw new RenderGraphCompilationException(
                    $"Pass '{name}' reads uninitialized range " +
                    $"[{use.Range.Offset}, {use.Range.Offset + use.Range.Size}) " +
                    $"of transient buffer '{buffer.Descriptor.Name}'.");
            }
        }

        public void Record(
            in RenderGraphBufferDefinition buffer,
            in RenderGraphBufferUse use,
            int passIndex,
            HashSet<int> dependencies)
        {
            if (_writers is not null) {
                AddBufferDependencies(dependencies, passIndex, CollectionsMarshal.AsSpan(_writers), use.Range);
            }
            if (!Writes(use.Access)) {
                (_readers ??= []).Add(new(passIndex, use.Range));
                return;
            }
            if (_readers is not null) {
                AddBufferDependencies(dependencies, passIndex, CollectionsMarshal.AsSpan(_readers), use.Range);
                RemoveMatchingBufferHistory(_readers, use.Range);
            }
            if (_writers is not null) {
                RemoveMatchingBufferHistory(_writers, use.Range);
            }
            if (!buffer.IsImported) {
                AddInitializedBufferRange(_initialized ??= [], use.Range);
            }
            (_writers ??= []).Add(new(passIndex, use.Range));
        }

        private static bool IsBufferCovered(
            List<RenderGraphBufferRange> initialized,
            RenderGraphBufferRange requested)
        {
            var end = requested.Offset + requested.Size;
            var cursor = requested.Offset;
            foreach (var range in initialized) {
                var rangeEnd = range.Offset + range.Size;
                if (rangeEnd <= cursor) {
                    continue;
                }
                if (range.Offset > cursor) {
                    return false;
                }

                cursor = Math.Max(cursor, rangeEnd);
                if (cursor >= end) {
                    return true;
                }
            }

            return false;
        }

        private static void AddInitializedBufferRange(
            List<RenderGraphBufferRange> initialized,
            RenderGraphBufferRange range)
        {
            var start = range.Offset;
            var end = start + range.Size;
            var index = 0;
            while (index < initialized.Count &&
                initialized[index].Offset + initialized[index].Size < start) {
                index++;
            }

            var first = index;
            while (index < initialized.Count && initialized[index].Offset <= end) {
                var previous = initialized[index];
                var previousEnd = previous.Offset + previous.Size;
                if (previous.Offset <= start && previousEnd >= end) {
                    return;
                }
                start = Math.Min(start, previous.Offset);
                end = Math.Max(end, previousEnd);
                index++;
            }
            if (index > first) {
                initialized.RemoveRange(first, index - first);
            }
            initialized.Insert(first, new RenderGraphBufferRange(start, end - start));
        }

        private static void AddBufferDependencies(
            HashSet<int> dependencies,
            int passIndex,
            ReadOnlySpan<Access> history,
            RenderGraphBufferRange range)
        {
            foreach (var previous in history) {
                if (RenderGraphValidation.Overlaps(range, previous.Range) &&
                    previous.PassIndex != passIndex) {
                    dependencies.Add(previous.PassIndex);
                }
            }
        }

        private static void RemoveMatchingBufferHistory(
            List<Access> history,
            RenderGraphBufferRange range)
        {
            for (var index = history.Count - 1; index >= 0; index--) {
                if (history[index].Range == range) {
                    history.RemoveAt(index);
                }
            }
        }

        private readonly record struct Access(int PassIndex, RenderGraphBufferRange Range);
    }

    private readonly record struct TextureHistory(
        int PassIndex,
        RenderGraphTextureSubresourceRange Subresources);
}
