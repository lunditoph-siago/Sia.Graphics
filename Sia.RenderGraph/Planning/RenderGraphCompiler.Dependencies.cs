using Sia.Graphics;
using System.Runtime.InteropServices;

namespace Sia.RenderGraph;

public static partial class RenderGraphCompiler
{
    private static HashSet<int>[] BuildDependencies(
        RenderGraphDefinition definition, out int[] declaredOrder, out HashSet<int>?[] orderOnly)
    {
        orderOnly = new HashSet<int>?[definition.PassCount];
        if (definition.PassCount == 0 && definition.TextureCount == 0) {
            declaredOrder = [];
            return [];
        }

        var dependencies = new HashSet<int>[definition.PassCount];
        for (var passIndex = 0; passIndex < definition.PassCount; passIndex++) {
            dependencies[passIndex] = [.. definition.Passes[passIndex].Dependencies];
        }

        var bufferHistory = new BufferHistory[definition.BufferCount];
        var textureReaders = new List<TextureHistory>?[definition.TextureCount];
        var textureWriters = new List<TextureHistory>?[definition.TextureCount];
        var validated = new TextureReadCache[definition.TextureCount];
        declaredOrder = SortPasses(definition, dependencies);
        foreach (var passIndex in declaredOrder) {
            var pass = definition.Passes[passIndex];
            var passDependencies = dependencies[passIndex];
            ValidateReads(
                definition,
                pass,
                bufferHistory,
                textureWriters,
                validated);

            foreach (ref readonly var use in pass.Buffers.AsSpan()) {
                bufferHistory[use.BufferIndex].Record(
                    definition.Buffers[use.BufferIndex], use, passIndex, passDependencies, ref orderOnly[passIndex]);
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
                    validated[use.TextureIndex] = default;
                    if (readers is { Count: > 0 }) {
                        AddTextureDependencies(orderOnly[passIndex] ??= [], passIndex,
                            CollectionsMarshal.AsSpan(readers), format, use.Subresources);
                    }
                    RemoveMatchingTextureHistory(readers, use.Subresources);
                    RemoveMatchingTextureHistory(writers, use.Subresources);
                }

                var history = Writes(use.Access) ? textureWriters : textureReaders;
                (history[use.TextureIndex] ??= []).Add(new TextureHistory(passIndex, use.Subresources, use.Store));
            }
        }

        for (var index = 0; index < definition.TextureCount; index++) {
            var texture = definition.Textures[index];
            if (texture.IsExported &&
                !ContentsAvailable(texture.Descriptor.Format, textureWriters[index],
                    RenderGraphTextureSubresourceRange.Whole.Normalize(texture.Descriptor), allowUnwritten: texture.IsImported)) {
                throw new RenderGraphCompilationException(
                    $"Cannot export uninitialized or discarded subresources of texture '{texture.Descriptor.Name}'.");
            }
        }

        return dependencies;

        static void ValidateReads(
            RenderGraphDefinition definition,
            RenderGraphPassDefinition pass,
            BufferHistory[] bufferHistory,
            List<TextureHistory>?[] textureWriters,
            TextureReadCache[] validated)
        {
            foreach (ref readonly var use in pass.Buffers.AsSpan()) {
                bufferHistory[use.BufferIndex].ValidateRead(definition.Buffers[use.BufferIndex], use, pass.Name);
            }

            foreach (var use in pass.Textures) {
                if (!Reads(use.Access) || validated[use.TextureIndex].Contains(use.Subresources)) {
                    continue;
                }
                var resource = definition.Textures[use.TextureIndex];
                if (!ContentsAvailable(resource.Descriptor.Format, textureWriters[use.TextureIndex],
                    use.Subresources, allowUnwritten: resource.IsImported)) {
                    throw new RenderGraphCompilationException(
                        $"Pass '{pass.Name}' reads uninitialized or discarded subresources of texture '{resource.Descriptor.Name}'.");
                }
                validated[use.TextureIndex].Add(use.Subresources);
            }
        }

        // Advance by layer intervals so large arrays need no per-layer history.
        static bool ContentsAvailable(RenderGraphTextureFormat format, List<TextureHistory>? writes,
            RenderGraphTextureSubresourceRange requested, bool allowUnwritten)
        {
            if (writes is null) return allowUnwritten;
            var aspects = RenderGraphValidation.GetFormatAspects(format);
            var requestedAspects = RenderGraphValidation.GetRequestedAspects(aspects, requested.Aspect);
            var layerEnd = requested.BaseArrayLayer + requested.ArrayLayerCount;
            for (var mip = requested.BaseMipLevel; mip < requested.BaseMipLevel + requested.MipLevelCount; mip++) {
                var layer = requested.BaseArrayLayer;
                while (layer < layerEnd) {
                    var next = layerEnd;
                    var remaining = requestedAspects;
                    for (var i = writes.Count - 1; i >= 0 && remaining != 0; i--) {
                        var write = writes[i];
                        var range = write.Subresources;
                        if (mip < range.BaseMipLevel || mip >= range.BaseMipLevel + range.MipLevelCount ||
                            layer >= range.BaseArrayLayer + range.ArrayLayerCount) continue;
                        var covered = remaining & RenderGraphValidation.GetRequestedAspects(aspects, range.Aspect);
                        if (covered == 0) continue;
                        if (layer < range.BaseArrayLayer) {
                            next = Math.Min(next, range.BaseArrayLayer);
                            continue;
                        }
                        if (write.Store == StoreOp.Discard) return false;
                        remaining &= ~covered;
                        next = Math.Min(next, range.BaseArrayLayer + range.ArrayLayerCount);
                    }
                    if (!allowUnwritten && remaining != 0) return false;
                    layer = next;
                }
            }
            return true;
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

    private static int FirstEndingAtOrAfter(List<RenderGraphBufferRange> ranges, ulong offset)
    {
        int low = 0, high = ranges.Count;
        while (low < high) {
            var middle = low + (high - low) / 2;
            var range = ranges[middle];
            if (range.Offset + range.Size < offset) low = middle + 1;
            else high = middle;
        }
        return low;
    }

    private struct TextureReadCache
    {
        private RenderGraphTextureSubresourceRange _latest, _previous;

        public readonly bool Contains(in RenderGraphTextureSubresourceRange range) =>
            _latest.MipLevelCount != 0 && (_latest.Contains(range) ||
                _previous.MipLevelCount != 0 && _previous.Contains(range));

        public void Add(in RenderGraphTextureSubresourceRange range) =>
            (_previous, _latest) = (_latest, range);
    }

    internal struct BufferHistory
    {
        private List<Access>? _readers;
        private List<Access>? _writers;
        private List<RenderGraphBufferRange>? _initialized;

        // Removing an access can leave these upper bounds higher than needed.
        private ulong _readerEnd, _writerEnd;

        public void Reset()
        {
            _readers?.Clear();
            _writers?.Clear();
            _initialized?.Clear();
            _readerEnd = _writerEnd = 0;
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
            HashSet<int> dependencies,
            ref HashSet<int>? ordering)
        {
            var end = use.Range.Offset + use.Range.Size;
            var checkWriters = use.Range.Offset < _writerEnd;
            if (checkWriters) {
                AddBufferDependencies(dependencies, passIndex, CollectionsMarshal.AsSpan(_writers), use.Range);
            }
            if (!Writes(use.Access)) {
                (_readers ??= []).Add(new(passIndex, use.Range));
                _readerEnd = Math.Max(_readerEnd, end);
                return;
            }
            if (use.Range.Offset < _readerEnd && _readers is { Count: > 0 }) {
                AddBufferDependencies(ordering ??= [], passIndex, CollectionsMarshal.AsSpan(_readers), use.Range);
                RemoveMatchingBufferHistory(_readers, use.Range);
            }
            if (checkWriters && _writers is not null) {
                RemoveMatchingBufferHistory(_writers, use.Range);
            }
            if (!buffer.IsImported) {
                AddInitializedBufferRange(_initialized ??= [], use.Range);
            }
            (_writers ??= []).Add(new(passIndex, use.Range));
            _writerEnd = Math.Max(_writerEnd, end);
        }

        public static bool IsBufferCovered(
            List<RenderGraphBufferRange> initialized,
            RenderGraphBufferRange requested)
        {
            // Adjacent writes are coalesced, so one interval must contain the entire request.
            var index = FirstEndingAtOrAfter(initialized, requested.Offset);
            if (index == initialized.Count) return false;
            var range = initialized[index];
            return range.Offset <= requested.Offset && requested.Offset + requested.Size <= range.Offset + range.Size;
        }

        public static void AddInitializedBufferRange(
            List<RenderGraphBufferRange> initialized,
            RenderGraphBufferRange range)
        {
            var start = range.Offset;
            var end = start + range.Size;
            if (initialized.Count == 0 || initialized[^1].Offset + initialized[^1].Size < start) {
                initialized.Add(range);
                return;
            }
            var last = initialized[^1];
            if (last.Offset + last.Size == start) {
                initialized[^1] = new(last.Offset, end - last.Offset);
                return;
            }

            var index = FirstEndingAtOrAfter(initialized, start);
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
        RenderGraphTextureSubresourceRange Subresources, StoreOp Store);
}
