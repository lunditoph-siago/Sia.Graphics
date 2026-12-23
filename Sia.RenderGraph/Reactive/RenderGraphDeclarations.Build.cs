using Sia.RenderGraph;

namespace Sia.Graphics.Reactive;

public abstract partial class RenderGraphDeclarations
{
    private CompiledRenderGraph BuildGraph()
    {
        var builder = new RenderGraphBuilder();
        var bufferHandles = new Dictionary<
            RenderGraphBufferKey, RenderGraphBufferHandle>(
                _buffers.Count + _importedBuffers.Count);
        var textureHandles = new Dictionary<
            RenderGraphTextureKey, RenderGraphTextureHandle>(
                _textures.Count + _importedTextures.Count);
        var passHandles = new Dictionary<
            RenderGraphPassKey, RenderGraphPassHandle>(_passes.Count);
        var passBuilders = new Dictionary<
            RenderGraphPassKey, RenderGraphPassBuilder>(_passes.Count);

        foreach (var (key, descriptor, imported) in EnumerateBuffers()) {
            var handle = imported
                ? builder.ImportBuffer(descriptor)
                : builder.CreateBuffer(descriptor);
            bufferHandles.Add(key, handle);
        }
        foreach (var (key, descriptor, imported) in EnumerateTextures()) {
            var handle = imported
                ? builder.ImportTexture(descriptor)
                : builder.CreateTexture(descriptor);
            textureHandles.Add(key, handle);
        }

        var orderedPasses = _passes.OrderBy(static item => item.Value.Order).ToArray();
        foreach (var (key, entry) in orderedPasses) {
            var pass = entry.Kind == RenderGraphPassKind.Compute
                ? builder.AddComputePass(entry.Name)
                : builder.AddPass(entry.Name);
            passBuilders.Add(key, pass);
            passHandles.Add(key, pass.Handle);
        }
        foreach (var (key, entry) in orderedPasses) {
            var pass = new RenderGraphPassDeclarationBuilder(
                passBuilders[key],
                bufferHandles,
                textureHandles,
                passHandles);
            entry.Declaration(pass);
        }

        foreach (var (key, entry) in Ordered(_exportedBuffers)) {
            if (!bufferHandles.TryGetValue(key, out var handle)) {
                throw new InvalidOperationException(
                    $"Exported render graph buffer '{key}' has not been registered.");
            }
            builder.Export(handle, entry.Value);
        }
        foreach (var (key, entry) in Ordered(_exportedTextures)) {
            if (!textureHandles.TryGetValue(key, out var handle)) {
                throw new InvalidOperationException(
                    $"Exported render graph texture '{key}' has not been registered.");
            }
            builder.Export(handle, entry.Value);
        }

        var graph = RenderGraphCompiler.Compile(builder.Build());
        _bufferHandles = bufferHandles;
        _textureHandles = textureHandles;
        _passHandles = passHandles;
        return graph;
    }

    private IEnumerable<(
        RenderGraphBufferKey Key,
        RenderGraphBufferDescriptor Descriptor,
        bool Imported)> EnumerateBuffers() =>
        _buffers
            .Select(static item => (item.Key, item.Value.Value, Imported: false))
            .Concat(_importedBuffers.Select(
                static item => (item.Key, item.Value.Value, Imported: true)))
            .OrderBy(static item => item.Key.Value, StringComparer.Ordinal);

    private IEnumerable<(
        RenderGraphTextureKey Key,
        RenderGraphTextureDescriptor Descriptor,
        bool Imported)> EnumerateTextures() =>
        _textures
            .Select(static item => (item.Key, item.Value.Value, Imported: false))
            .Concat(_importedTextures.Select(
                static item => (item.Key, item.Value.Value, Imported: true)))
            .OrderBy(static item => item.Key.Value, StringComparer.Ordinal);

    private static IEnumerable<KeyValuePair<TKey, TValue>> Ordered<TKey, TValue>(
        Dictionary<TKey, TValue> entries)
        where TKey : notnull =>
        entries.OrderBy(static item => item.Key.ToString(), StringComparer.Ordinal);
}
