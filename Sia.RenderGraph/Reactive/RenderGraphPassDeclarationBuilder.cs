using System.Runtime.InteropServices;
using Sia.RenderGraph;

namespace Sia.Graphics.Reactive;

public sealed class RenderGraphPassDeclarationBuilder
{
    private readonly List<(RenderGraphBufferKey Key, RenderGraphAccess Access, RenderGraphBufferUsage Usage,
        RenderGraphBufferRange Range)> _buffers = [];
    private readonly List<(RenderGraphTextureKey Key, RenderGraphAccess Access, RenderGraphTextureUsage Usage,
        RenderGraphTextureSubresourceRange Range, StoreOp Store)> _textures = [];
    private readonly List<RenderGraphPassKey> _dependencies = [];
    private bool _sideEffect;

    public RenderGraphPassDeclarationBuilder Read(
        RenderGraphBufferKey buffer,
        RenderGraphBufferUsage usage,
        RenderGraphBufferRange range = default)
    {
        _buffers.Add((buffer, RenderGraphAccess.Read, usage, range));
        return this;
    }

    public RenderGraphPassDeclarationBuilder Write(
        RenderGraphBufferKey buffer,
        RenderGraphBufferUsage usage,
        RenderGraphBufferRange range = default)
    {
        _buffers.Add((buffer, RenderGraphAccess.Write, usage, range));
        return this;
    }

    public RenderGraphPassDeclarationBuilder ReadWrite(
        RenderGraphBufferKey buffer,
        RenderGraphBufferUsage usage,
        RenderGraphBufferRange range = default)
    {
        _buffers.Add((buffer, RenderGraphAccess.ReadWrite, usage, range));
        return this;
    }

    public RenderGraphPassDeclarationBuilder Read(
        RenderGraphTextureKey texture,
        RenderGraphTextureUsage usage,
        RenderGraphTextureSubresourceRange subresources = default)
    {
        _textures.Add((texture, RenderGraphAccess.Read, usage, subresources, StoreOp.Store));
        return this;
    }

    public RenderGraphPassDeclarationBuilder Write(
        RenderGraphTextureKey texture,
        RenderGraphTextureUsage usage,
        RenderGraphTextureSubresourceRange subresources = default,
        StoreOp store = StoreOp.Store)
    {
        _textures.Add((texture, RenderGraphAccess.Write, usage, subresources, store));
        return this;
    }

    public RenderGraphPassDeclarationBuilder ReadWrite(
        RenderGraphTextureKey texture,
        RenderGraphTextureUsage usage,
        RenderGraphTextureSubresourceRange subresources = default,
        StoreOp store = StoreOp.Store)
    {
        _textures.Add((texture, RenderGraphAccess.ReadWrite, usage, subresources, store));
        return this;
    }

    public RenderGraphPassDeclarationBuilder DependsOn(RenderGraphPassKey dependency)
    {
        _dependencies.Add(dependency);
        return this;
    }

    public RenderGraphPassDeclarationBuilder MarkSideEffect()
    {
        _sideEffect = true;
        return this;
    }

    public bool Matches(RenderGraphPassDeclarationBuilder? other)
        => other is not null && _sideEffect == other._sideEffect
            && CollectionsMarshal.AsSpan(_buffers).SequenceEqual(CollectionsMarshal.AsSpan(other._buffers))
            && CollectionsMarshal.AsSpan(_textures).SequenceEqual(CollectionsMarshal.AsSpan(other._textures))
            && CollectionsMarshal.AsSpan(_dependencies).SequenceEqual(CollectionsMarshal.AsSpan(other._dependencies));

    public void Clear()
    {
        _buffers.Clear();
        _textures.Clear();
        _dependencies.Clear();
        _sideEffect = false;
    }

    public void AppendTo(RenderGraphPassDeclarationBuilder pass)
    {
        ArgumentNullException.ThrowIfNull(pass);
        pass._buffers.AddRange(_buffers);
        pass._textures.AddRange(_textures);
        pass._dependencies.AddRange(_dependencies);
        pass._sideEffect |= _sideEffect;
    }

    internal void Apply(RenderGraphPassBuilder pass,
        IReadOnlyDictionary<RenderGraphBufferKey, RenderGraphBufferHandle> buffers,
        IReadOnlyDictionary<RenderGraphTextureKey, RenderGraphTextureHandle> textures,
        IReadOnlyDictionary<RenderGraphPassKey, RenderGraphPassHandle> passes)
    {
        ArgumentNullException.ThrowIfNull(pass);
        ArgumentNullException.ThrowIfNull(buffers);
        ArgumentNullException.ThrowIfNull(textures);
        ArgumentNullException.ThrowIfNull(passes);
        foreach (var use in _buffers) {
            if (!buffers.TryGetValue(use.Key, out var buffer))
                throw new InvalidOperationException($"Render graph buffer '{use.Key}' has not been registered.");
            pass.Add(buffer, use.Access, use.Usage, use.Range);
        }
        foreach (var use in _textures) {
            if (!textures.TryGetValue(use.Key, out var texture))
                throw new InvalidOperationException($"Render graph texture '{use.Key}' has not been registered.");
            pass.Add(texture, use.Access, use.Usage, use.Range, use.Store);
        }
        foreach (var dependency in _dependencies) {
            if (!passes.TryGetValue(dependency, out var handle))
                throw new InvalidOperationException($"Render graph pass '{dependency}' has not been registered.");
            pass.DependsOn(handle);
        }
        if (_sideEffect) pass.MarkSideEffect();
    }
}
