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
        var id = NextRegistrationId();
        _buffers.Add(key, new(id, descriptor));
        StructureChanged();
        return new(() => Remove(_buffers, key, id));
    }

    public RenderGraphRegistration RegisterImportedBuffer(
        RenderGraphBufferKey key,
        RenderGraphBufferDescriptor descriptor)
    {
        CheckMutable();
        EnsureBufferKeyAvailable(key);
        var id = NextRegistrationId();
        _importedBuffers.Add(key, new(id, descriptor));
        StructureChanged();
        return new(() => Remove(_importedBuffers, key, id));
    }

    public RenderGraphRegistration RegisterTexture(
        RenderGraphTextureKey key,
        RenderGraphTextureDescriptor descriptor)
    {
        CheckMutable();
        EnsureTextureKeyAvailable(key);
        var id = NextRegistrationId();
        _textures.Add(key, new(id, descriptor));
        StructureChanged();
        return new(() => Remove(_textures, key, id));
    }

    public RenderGraphRegistration RegisterImportedTexture(
        RenderGraphTextureKey key,
        RenderGraphTextureDescriptor descriptor)
    {
        CheckMutable();
        EnsureTextureKeyAvailable(key);
        var id = NextRegistrationId();
        _importedTextures.Add(key, new(id, descriptor));
        StructureChanged();
        return new(() => Remove(_importedTextures, key, id));
    }

    public RenderGraphRegistration RegisterBufferExport(
        RenderGraphBufferKey key,
        RenderGraphBufferUsage usage = RenderGraphBufferUsage.None)
    {
        CheckMutable();
        Validate(key);
        var id = NextRegistrationId();
        AddUnique(_exportedBuffers, key, new(id, usage), "buffer export");
        StructureChanged();
        return new(() => Remove(_exportedBuffers, key, id));
    }

    public RenderGraphRegistration RegisterTextureExport(
        RenderGraphTextureKey key,
        RenderGraphTextureUsage usage = RenderGraphTextureUsage.None)
    {
        CheckMutable();
        Validate(key);
        var id = NextRegistrationId();
        AddUnique(_exportedTextures, key, new(id, usage), "texture export");
        StructureChanged();
        return new(() => Remove(_exportedTextures, key, id));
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
        var id = NextRegistrationId();
        if (!_passes.TryAdd(key, new(id, order, name, declaration, kind))) {
            throw Duplicate("pass", key);
        }
        StructureChanged();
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
    {
        CheckMutable();
        ArgumentNullException.ThrowIfNull(value);
        var id = NextRegistrationId();
        AddUnique(entries, key, new(id, value), "binding");
        dirty?.Add(key);
        BindingsChanged();
        return new(() => {
            if (!entries.TryGetValue(key, out var current) || current.Id != id) return;
            CheckMutable();
            entries.Remove(key);
            dirty?.Add(key);
            BindingsChanged();
        });
    }

    protected virtual void BindingsChanged() => Invalidate();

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
        _passes.Remove(key);
        StructureChanged();
    }

    private void Remove<TKey, TValue>(Dictionary<TKey, Entry<TValue>> entries, TKey key, long id)
        where TKey : notnull
    {
        if (_disposed || !entries.TryGetValue(key, out var entry) || entry.Id != id) return;
        CheckMutable();
        entries.Remove(key);
        StructureChanged();
    }

    private void StructureChanged()
    {
        StructureVersion++;
        _graph = null;
        Invalidate();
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
