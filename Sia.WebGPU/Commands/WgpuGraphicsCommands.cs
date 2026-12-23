using Sia.Graphics;

namespace Sia.WebGPU;

/// <summary>Open one pass per dispatch or draw. The device ends and releases the borrowed pass.</summary>
public sealed class WgpuGraphicsCommands
{
    private readonly WgpuGraphicsDevice _device;
    private WgpuHandle<WGPUCommandEncoder> _encoder;
    private WgpuHandle<WGPUComputePassEncoder> _computePass;
    private WgpuHandle<WGPURenderPassEncoder> _renderPass;

    internal WgpuHandle<WGPUCommandEncoder> Encoder => _encoder;
    internal WgpuHandle<WGPUComputePassEncoder> ComputePass => _computePass;
    internal WgpuHandle<WGPURenderPassEncoder> RenderPass => _renderPass;
    internal bool Binding { get; set; }
    internal void Close() => Wgpu.Release(ref _encoder);

    internal WgpuGraphicsCommands(WgpuGraphicsDevice device)
    {
        _device = device;
        _encoder = Wgpu.CreateCommandEncoder(device.Device);
    }

    public WgpuHandle<WGPUComputePassEncoder> BeginComputePass()
    {
        CheckIdle();
        return _computePass = Wgpu.BeginComputePass(_encoder);
    }

    public WgpuHandle<WGPURenderPassEncoder> BeginRenderPass(in WGPURenderPassDescriptor descriptor)
    {
        CheckIdle();
        return _renderPass = Wgpu.BeginRenderPass(_encoder, in descriptor);
    }

    public unsafe WgpuHandle<WGPURenderPassEncoder> BeginRenderPass(in RenderTarget target)
    {
        CheckIdle();
        var view = WGPUTextureViewDescriptor.Default;
        view.Dimension = WGPUTextureViewDimension._2D;
        view.BaseMipLevel = target.Color.Range.FirstMip;
        view.BaseArrayLayer = target.Color.Range.FirstLayer;
        view.MipLevelCount = view.ArrayLayerCount = 1;
        var color = Wgpu.CreateTextureView(_device.GetTexture(target.Color.Id), in view);
        try {
            var clear = target.ClearColor;
            var attachment = WGPURenderPassColorAttachment.Default;
            attachment.View = color.Pointer;
            attachment.ClearValue = new() { R = clear.X, G = clear.Y, B = clear.Z, A = clear.W };
            attachment.LoadOp = target.Load == LoadOp.Clear ? WGPULoadOp.Clear : WGPULoadOp.Load;
            attachment.StoreOp = target.Store == StoreOp.Store ? WGPUStoreOp.Store : WGPUStoreOp.Discard;
            var descriptor = WGPURenderPassDescriptor.Default;
            descriptor.ColorAttachmentCount = 1;
            descriptor.ColorAttachments = &attachment;
            return BeginRenderPass(in descriptor);
        }
        finally {
            Wgpu.Release(ref color);
        }
    }

    private void CheckIdle()
    {
        ObjectDisposedException.ThrowIf(_encoder.IsNull, this);
        if (!Binding)
            throw new InvalidOperationException("Open a WebGPU pass while binding a pipeline.");
        if (!_computePass.IsNull || !_renderPass.IsNull)
            throw new InvalidOperationException("A WebGPU pass is already open.");
    }

    internal void EndPass()
    {
        Binding = false;
        if (!_computePass.IsNull) {
            try {
                Wgpu.EndComputePass(_computePass);
            }
            finally {
                Wgpu.Release(ref _computePass);
            }
        }
        if (!_renderPass.IsNull) {
            try {
                Wgpu.EndRenderPass(_renderPass);
            }
            finally {
                Wgpu.Release(ref _renderPass);
            }
        }
    }
}
