using Sia.RenderGraph;

namespace Sia.Graphics.Reactive;

public abstract partial class RenderGraphDeclarations
{
    public RenderGraphRegistration RegisterBuffer(
        RenderGraphBufferKey key,
        RenderGraphBufferDescriptor descriptor)
    {
        CheckMutable();
        EnsureBufferKeyAvailable(key);
        return Register(_buffers, key, descriptor);
    }

    public RenderGraphRegistration RegisterImportedBuffer(
        RenderGraphBufferKey key,
        RenderGraphBufferDescriptor descriptor)
    {
        CheckMutable();
        EnsureBufferKeyAvailable(key);
        return Register(_importedBuffers, key, descriptor);
    }

    public RenderGraphRegistration RegisterTexture(
        RenderGraphTextureKey key,
        RenderGraphTextureDescriptor descriptor)
    {
        CheckMutable();
        EnsureTextureKeyAvailable(key);
        return Register(_textures, key, descriptor);
    }

    public RenderGraphRegistration RegisterImportedTexture(
        RenderGraphTextureKey key,
        RenderGraphTextureDescriptor descriptor)
    {
        CheckMutable();
        EnsureTextureKeyAvailable(key);
        return Register(_importedTextures, key, descriptor);
    }

    public RenderGraphRegistration RegisterBufferExport(
        RenderGraphBufferKey key,
        RenderGraphBufferUsage usage = RenderGraphBufferUsage.None)
    {
        CheckMutable();
        Validate(key);
        if (_exportedBuffers.ContainsKey(key)) throw Duplicate("buffer export", key);
        return Register(_exportedBuffers, key, usage);
    }

    public RenderGraphRegistration RegisterTextureExport(
        RenderGraphTextureKey key,
        RenderGraphTextureUsage usage = RenderGraphTextureUsage.None)
    {
        CheckMutable();
        Validate(key);
        if (_exportedTextures.ContainsKey(key)) throw Duplicate("texture export", key);
        return Register(_exportedTextures, key, usage);
    }

    private RenderGraphRegistration Register<TKey, TValue>(
        Dictionary<TKey, Entry<TValue>> entries, TKey key, TValue value)
        where TKey : notnull
    {
        InvalidateStructure();
        var id = NextRegistrationId();
        entries.Add(key, new(id, value));
        return new(() => Remove(entries, key, id));
    }

    public RenderGraphRegistration RegisterPass(
        RenderGraphPassKey key,
        string name,
        RenderGraphPassDeclaration declaration,
        RenderGraphPassKind kind = RenderGraphPassKind.Render) =>
        RegisterPass(key, name, declaration, kind, ReservePassOrder());

    internal long ReservePassOrder()
    {
        CheckMutable();
        return NextRegistrationId();
    }

    internal RenderGraphRegistration RegisterPass(
        RenderGraphPassKey key,
        string name,
        RenderGraphPassDeclaration declaration,
        RenderGraphPassKind kind,
        long order)
    {
        CheckMutable();
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(declaration);
        if (!Enum.IsDefined(kind)) throw new ArgumentOutOfRangeException(nameof(kind));
        Validate(key);
        if (_passes.ContainsKey(key)) throw Duplicate("pass", key);
        InvalidateStructure();
        var id = NextRegistrationId();
        _passes.Add(key, new(id, order, name, declaration, kind));
        return new(() => RemovePass(key, id));
    }

    protected static void AddUnique<TKey, TValue>(
        Dictionary<TKey, TValue> entries,
        TKey key,
        TValue value,
        string kind)
        where TKey : notnull
    {
        if (!entries.TryAdd(key, value)) {
            throw Duplicate(kind, key);
        }
    }

    protected RenderGraphRegistration Bind<TKey, TValue>(Dictionary<TKey, Entry<TValue>> entries,
        TKey key, TValue value, HashSet<TKey>? dirty = null)
        where TKey : notnull
        where TValue : notnull
    {
        CheckMutable();
        ArgumentNullException.ThrowIfNull(value);
        if (entries.ContainsKey(key)) throw Duplicate("binding", key);
        BindingsChanged();
        var id = NextRegistrationId();
        AddUnique(entries, key, new(id, value), "binding");
        dirty?.Add(key);
        return new(() => {
            if (!entries.TryGetValue(key, out var current) || current.Id != id) return;
            CheckMutable();
            BindingsChanged();
            entries.Remove(key);
            dirty?.Add(key);
        });
    }

    protected virtual void BindingsChanged() => Invalidate();

    protected void ValidateImportedBindings<TBuffer, TTexture>(CompiledRenderGraph graph,
        Dictionary<RenderGraphBufferKey, Entry<TBuffer>> buffers,
        Dictionary<RenderGraphTextureKey, Entry<TTexture>> textures, RenderGraphTextureHandle frame = default)
    {
        foreach (var key in buffers.Keys) {
            if (!_importedBuffers.ContainsKey(key))
                throw new InvalidOperationException($"Buffer '{key}' is not an import.");
        }
        foreach (var key in textures.Keys) {
            if (!_importedTextures.ContainsKey(key))
                throw new InvalidOperationException($"Texture '{key}' is not an import.");
        }
        foreach (var key in _importedBuffers.Keys) {
            if (!buffers.ContainsKey(key) && graph.GetLifetime(_bufferHandles[key]).IsUsed)
                throw new InvalidOperationException($"Imported buffer '{key}' has not been bound.");
        }
        foreach (var key in _importedTextures.Keys) {
            var handle = _textureHandles[key];
            if (handle != frame && !textures.ContainsKey(key) && graph.GetLifetime(handle).IsUsed)
                throw new InvalidOperationException($"Imported texture '{key}' has not been bound.");
        }
    }

    private void EnsureBufferKeyAvailable(RenderGraphBufferKey key)
    {
        Validate(key);
        if (_buffers.ContainsKey(key) || _importedBuffers.ContainsKey(key)) {
            throw Duplicate("buffer", key);
        }
    }

    private void EnsureTextureKeyAvailable(RenderGraphTextureKey key)
    {
        Validate(key);
        if (_textures.ContainsKey(key) || _importedTextures.ContainsKey(key)) {
            throw Duplicate("texture", key);
        }
    }

    private void RemovePass(RenderGraphPassKey key, long id)
    {
        if (_disposed || !_passes.TryGetValue(key, out var entry) || entry.Id != id) {
            return;
        }
        CheckMutable();
        InvalidateStructure();
        _passes.Remove(key);
    }

    private void Remove<TKey, TValue>(Dictionary<TKey, Entry<TValue>> entries, TKey key, long id)
        where TKey : notnull
    {
        if (_disposed || !entries.TryGetValue(key, out var entry) || entry.Id != id) return;
        CheckMutable();
        InvalidateStructure();
        entries.Remove(key);
    }

    // Releasing the old plan can fail while a device is busy. Keep registrations
    // and their removal tokens intact until invalidation succeeds.
    private void InvalidateStructure()
    {
        Invalidate();
        StructureVersion++;
        _graph = null;
    }

    private static InvalidOperationException Duplicate<TKey>(string kind, TKey key) =>
        new($"Render graph {kind} '{key}' is already registered.");

    protected static void Validate(RenderGraphBufferKey key) => ValidateKey(key.Value);

    protected static void Validate(RenderGraphTextureKey key) => ValidateKey(key.Value);

    protected static void Validate(RenderGraphPassKey key) => ValidateKey(key.Value);

    private static void ValidateKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) {
            throw new ArgumentException("A render graph key cannot be empty.", nameof(key));
        }
    }
}
