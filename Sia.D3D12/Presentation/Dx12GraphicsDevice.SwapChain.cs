using Sia.Graphics;
using Resource = Sia.D3D12.ComPtr<Sia.D3D12.Native.ID3D12Resource>;

namespace Sia.D3D12;

public sealed partial class Dx12GraphicsDevice
{
    private sealed class Dx12SwapChain(Dx12Surface surface, nint window, Format format, PresentMode mode, TextureUsage usage)
        : SwapChainBase(surface, format, mode, usage)
    {
        private readonly Dx12GraphicsDevice _device = (Dx12GraphicsDevice)surface.Device;
        private readonly Resource?[] _buffers = new Resource?[k_FrameCount];
        private ComPtr<IDXGISwapChain3>? _chain;
        private PixelSize _size;
        private uint _tearingFlag;
        private bool _occluded;

        protected override FrameStatus AcquireCore(PixelSize size, out Resource texture, out PixelSize actual)
        {
            texture = null!;
            actual = default;
            if (IsWindow(window) == 0) return FrameStatus.SurfaceLost;
            // Flip-model swap chains need not return DXGI_STATUS_OCCLUDED when minimized.
            if (IsIconic(window) != 0) return FrameStatus.Skipped;
            size = new(Math.Min(size.Width, k_MaxSurfaceSize), Math.Min(size.Height, k_MaxSurfaceSize));
            try {
                if (_chain == null) {
                    using var factory = Dx12.CreateFactory();
                    _tearingFlag = PresentMode == PresentMode.Immediate && Dx12.SupportsTearing(factory)
                        ? (uint)DXGI_SWAP_CHAIN_FLAG.DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING : 0u;
                    var desc = new DXGI_SWAP_CHAIN_DESC1 {
                        Width = size.Width,
                        Height = size.Height,
                        Format = ViewFormat(Format),
                        SampleDesc = new() { Count = 1 },
                        BufferUsage = 0x20, // DXGI_USAGE_RENDER_TARGET_OUTPUT
                        BufferCount = k_FrameCount,
                        SwapEffect = DXGI_SWAP_EFFECT.DXGI_SWAP_EFFECT_FLIP_DISCARD,
                        AlphaMode = DXGI_ALPHA_MODE.DXGI_ALPHA_MODE_IGNORE,
                        Flags = _tearingFlag
                    };
                    var chain = Dx12.CreateSwapChainForHwnd(factory, _device._queue, window, desc);
                    try {
                        Dx12.MakeWindowAssociation(factory, window, 2); // DXGI_MWA_NO_ALT_ENTER
                        _chain = chain;
                    }
                    catch {
                        chain.Dispose();
                        throw;
                    }
                    _size = size;
                }
                else if (size != _size) {
                    _device.DrainPresentation();
                    ReleaseBuffers();
                    Dx12.ResizeBuffers(_chain, size.Width, size.Height, flags: _tearingFlag);
                    _size = size;
                }

                if (_occluded) {
                    var status = Status(Dx12.Present(_chain, 0, 1)); // DXGI_PRESENT_TEST
                    if (status != FrameStatus.Success) return status;
                }
                var index = Dx12.GetCurrentBackBufferIndex(_chain);
                if (index >= _buffers.Length)
                    return Device.IsLost ? FrameStatus.DeviceLost : FrameStatus.RecreateSwapChain;
                texture = _buffers[index] ??= Dx12.GetBuffer(_chain, index);
                actual = _size;
                return FrameStatus.Success;
            }
            catch (Exception error) when (TryMapError(error, out var status)) {
                return status;
            }
        }

        protected override FrameStatus PresentCore()
        {
            if (IsWindow(window) == 0) return FrameStatus.SurfaceLost;
            try {
                const uint allowTearing = 0x200; // DXGI_PRESENT_ALLOW_TEARING
                return Status(Dx12.Present(_chain!, PresentMode == PresentMode.Fifo ? 1u : 0u,
                    _tearingFlag != 0 ? allowTearing : 0u));
            }
            catch (Exception error) when (TryMapError(error, out var status)) {
                return status;
            }
        }

        private FrameStatus Status(int result)
        {
            _occluded = result == 0x087A0001; // DXGI_STATUS_OCCLUDED
            return result switch {
                0x087A0001 or 0x087A0008 or unchecked((int)0x887A000A) => FrameStatus.Skipped,
                0x087A0007 => FrameStatus.RecreateSwapChain, // DXGI_STATUS_MODE_CHANGED
                _ => FrameStatus.Success
            };
        }

        private bool TryMapError(Exception error, out FrameStatus status)
        {
            status = unchecked((uint)error.HResult) switch {
                _ when _device.DeviceRemoved(error) => FrameStatus.DeviceLost,
                0x887A0026 => FrameStatus.SurfaceLost, // DXGI_ERROR_ACCESS_LOST
                0x887A0029 => FrameStatus.RecreateSwapChain, // DXGI_ERROR_RESTRICT_TO_OUTPUT_STALE
                _ when IsWindow(window) == 0 => FrameStatus.SurfaceLost,
                _ => FrameStatus.Success
            };
            return status != FrameStatus.Success;
        }

        // The lease borrows a chain-owned buffer. An abandoned frame leaves DXGI's
        // current index unchanged and all submitted draws restore PRESENT.
        protected override void ReleaseCore(FrameDisposition disposition) { }

        private void ReleaseBuffers()
        {
            foreach (var buffer in _buffers) buffer?.Dispose();
            Array.Clear(_buffers);
        }

        protected override ValueTask DisposeCoreAsync()
        {
            if (_chain == null) return ValueTask.CompletedTask;
            try {
                _device.DrainPresentation();
            }
            catch (Exception error) when (_device.DeviceRemoved(error)) {
                // There is no live queue left to drain. Release the chain even on removal.
            }
            finally {
                ReleaseBuffers();
                _chain.Dispose();
                _chain = null;
            }
            return ValueTask.CompletedTask;
        }
    }
}
