using Sia.WebGPU;

namespace Sia.Graphics.Reactive;

public sealed partial class WgpuRenderGraphRegistry
{
    public RenderGraphRegistration BindImportedBuffer(
        RenderGraphBufferKey key,
        WgpuHandle<WGPUBuffer> buffer)
    {
        ThrowIfDisposed();
        Validate(key);
        if (buffer.IsNull) {
            throw new ArgumentException(
                "An imported render graph buffer cannot use a null handle.",
                nameof(buffer));
        }
        return Bind(_bufferBindings, key, buffer, _dirtyBufferBindings);
    }

    public RenderGraphRegistration BindImportedTexture(
        RenderGraphTextureKey key,
        WgpuHandle<WGPUTexture> texture)
    {
        ThrowIfDisposed();
        Validate(key);
        if (texture.IsNull) {
            throw new ArgumentException(
                "An imported render graph texture cannot use a null handle.",
                nameof(texture));
        }
        return Bind(_textureBindings, key, texture, _dirtyTextureBindings);
    }

    public RenderGraphRegistration BindPassHandler(
        RenderGraphPassKey key,
        WgpuReactiveRenderGraphPassHandler handler)
    {
        ThrowIfDisposed();
        Validate(key);
        ArgumentNullException.ThrowIfNull(handler);
        return Bind(_passHandlers, key, handler, _dirtyPassHandlers);
    }

    protected override void BindingsChanged()
    {
        _bindingVersion++;
        _preparedBindingVersion = -1;
        _executedVersion = -1;
    }
}
