using Sia.RenderGraph;
using Sia.WebGPU;

namespace Sia.Graphics.Reactive;

public sealed partial class WgpuRenderGraphRegistry
{
    private readonly Dictionary<RenderGraphPassKey, (long HandlerId, ReactiveRenderGraphPassAdapter Adapter)>
        _passAdapters = [];

    private WgpuRenderGraphBindings BuildBindings(WgpuRenderGraphPlan plan)
    {
        var retained = _bindings != null && ReferenceEquals(_bindings.Plan, plan);
        var bindings = retained
            ? _bindings!
            : new WgpuRenderGraphBindings(plan);
        var rebuild = !retained
            || HasRemoved(_dirtyBufferBindings, _bufferBindings)
            || HasRemoved(_dirtyTextureBindings, _textureBindings)
            || HasRemoved(_dirtyPassHandlers, _passHandlers);
        if (rebuild) {
            bindings.Clear();
            foreach (var (key, entry) in _bufferBindings) { BindBuffer(key, entry); }
            foreach (var (key, entry) in _textureBindings) { BindTexture(key, entry); }
            foreach (var (key, entry) in _passHandlers) { BindHandler(key, entry); }
            ValidateImportedBindings(plan);
        }
        else {
            foreach (var key in _dirtyBufferBindings) { BindBuffer(key, _bufferBindings[key]); }
            foreach (var key in _dirtyTextureBindings) { BindTexture(key, _textureBindings[key]); }
            foreach (var key in _dirtyPassHandlers) { BindHandler(key, _passHandlers[key]); }
        }
        _dirtyBufferBindings.Clear();
        _dirtyTextureBindings.Clear();
        _dirtyPassHandlers.Clear();
        return bindings;

        void BindBuffer(RenderGraphBufferKey key, Entry<WgpuHandle<WGPUBuffer>> entry)
        {
            if (!_importedBuffers.ContainsKey(key) ||
                !_bufferHandles.TryGetValue(key, out var handle)) {
                throw new InvalidOperationException(
                    $"Bound render graph buffer '{key}' is not an imported buffer.");
            }
            bindings.Bind(handle, entry.Value);
        }

        void BindTexture(RenderGraphTextureKey key, Entry<WgpuHandle<WGPUTexture>> entry)
        {
            if (!_importedTextures.ContainsKey(key) ||
                !_textureHandles.TryGetValue(key, out var handle)) {
                throw new InvalidOperationException(
                    $"Bound render graph texture '{key}' is not an imported texture.");
            }
            bindings.Bind(handle, entry.Value);
        }

        void BindHandler(RenderGraphPassKey key, Entry<WgpuReactiveRenderGraphPassHandler> entry)
        {
            if (!_passHandles.TryGetValue(key, out var handle)) {
                throw new InvalidOperationException(
                    $"Bound render graph pass '{key}' has not been registered.");
            }
            if (plan.Graph.IsPassLive(handle)) {
                bindings.SetPassHandler(handle, GetOrCreateAdapter(key, entry).Handler);
            }
        }
    }

    private static bool HasRemoved<TKey, TValue>(HashSet<TKey> dirty, Dictionary<TKey, TValue> entries)
        where TKey : notnull
    {
        foreach (var key in dirty) {
            if (!entries.ContainsKey(key)) { return true; }
        }
        return false;
    }

    private ReactiveRenderGraphPassAdapter GetOrCreateAdapter(
        RenderGraphPassKey key,
        Entry<WgpuReactiveRenderGraphPassHandler> entry)
    {
        if (_passAdapters.TryGetValue(key, out var cached) && cached.HandlerId == entry.Id) {
            return cached.Adapter;
        }

        var adapter = new ReactiveRenderGraphPassAdapter(
            entry.Value,
            _bufferHandles,
            _textureHandles);
        _passAdapters[key] = (entry.Id, adapter);
        return adapter;
    }

    private void ValidateImportedBindings(WgpuRenderGraphPlan plan)
    {
        foreach (var (key, handle) in _bufferHandles) {
            if (plan.Graph.IsImported(handle) &&
                plan.Graph.GetLifetime(handle).IsUsed &&
                !_bufferBindings.ContainsKey(key)) {
                throw new InvalidOperationException(
                    $"Imported render graph buffer '{key}' has not been bound.");
            }
        }
        foreach (var (key, handle) in _textureHandles) {
            if (plan.Graph.IsImported(handle) &&
                plan.Graph.GetLifetime(handle).IsUsed &&
                !_textureBindings.ContainsKey(key)) {
                throw new InvalidOperationException(
                    $"Imported render graph texture '{key}' has not been bound.");
            }
        }
    }

}
