using Sia.Graphics;
using Sia.Shader.Artifacts;
using Sia.Shader.Layout;
using static Sia.D3D12.Native.D3D12_DESCRIPTOR_RANGE_TYPE;
using static Sia.D3D12.Native.D3D12_RESOURCE_STATES;
using Commands = Sia.D3D12.ComPtr<Sia.D3D12.Native.ID3D12GraphicsCommandList>;
using Resource = Sia.D3D12.ComPtr<Sia.D3D12.Native.ID3D12Resource>;

namespace Sia.D3D12;

public sealed partial class Dx12GraphicsDevice
{
    // Custom BindRender callbacks own their root signature. Only linked
    // pipelines reserve root parameter zero for the portable draw origin.
    private bool _portableDraw;

    protected override ShaderTarget Target => ShaderTarget.Dxil;

    protected override IDisposable? RenderEmptyCore(Commands commands, in RenderTarget target)
    {
        if (target.Load != LoadOp.Clear) return null;
        var texture = GetTexture(target.Color.Id);
        var range = target.Color.Range;
        var subresource = range.FirstLayer * GetTextureDesc(target.Color.Id).Mips + range.FirstMip;
        var allocation = new Descriptors(this);
        try {
            Dx12.Transition(commands, texture, D3D12_RESOURCE_STATE_COMMON, D3D12_RESOURCE_STATE_RENDER_TARGET, subresource);
            allocation.BeginRender(commands, target);
            Dx12.Transition(commands, texture, D3D12_RESOURCE_STATE_RENDER_TARGET, D3D12_RESOURCE_STATE_COMMON, subresource);
            return allocation;
        }
        catch {
            allocation.Dispose();
            throw;
        }
    }

    protected override NativePipeline CreateComputeCore(ShaderArtifact shader)
    {
        var group = shader.Entry.Workgroup!.Value;
        if (group.X > 1024 || group.Y > 1024 || group.Z > 64 || group.X * group.Y * group.Z > 1024)
            throw new NotSupportedException("The workgroup exceeds the D3D12 compute limits.");
        return new Pipeline(this, shader);
    }

    protected override NativePipeline CreateRenderCore(ShaderArtifact vertex, ShaderArtifact fragment, Format color)
        => new Pipeline(this, vertex, fragment, color);

    private sealed class Pipeline : NativePipeline
    {
        private readonly Dx12GraphicsDevice _device;
        private readonly ComPtr<ID3D12RootSignature> _signature;
        private readonly ComPtr<ID3D12PipelineState> _state;
        private readonly int _views;
        private readonly int _samplers;
        private readonly Dictionary<(Resource Resource, uint Subresource), D3D12_RESOURCE_STATES> _states = [];

        public Pipeline(Dx12GraphicsDevice device, ShaderArtifact shader,
            ShaderArtifact? fragment = null, Format color = default)
        {
            _device = device;
            foreach (var binding in shader.Layout.GetBindings()) {
                if (binding.Kind == BindingKind.Sampler) _samplers++;
                else _views++;
                if (binding.Kind == BindingKind.StorageBuffer &&
                    (binding.Data!.Stride % 4 != 0 || binding.Data.Stride > 2048))
                    throw new NotSupportedException($"Invalid D3D12 structure stride for slot {binding.Slot.Index}.");
            }
            _signature = CreateSignature(device.Device, shader.Bindings.Span, _views, _samplers, fragment != null);
            try {
                _state = fragment is null
                    ? Dx12.CreateComputePipeline(device.Device, _signature, shader.Code.Span)
                    : Dx12.CreateGraphicsPipeline(device.Device, _signature,
                        shader.Code.Span, fragment.Code.Span, RenderState(color));
            }
            catch {
                _signature.Dispose();
                throw;
            }
        }

        // One table per shader-visible heap. Each range maps its logical slot
        // to an explicit register and space, independent of binding order.
        private static unsafe ComPtr<ID3D12RootSignature> CreateSignature(ComPtr<ID3D12Device> device,
            ReadOnlySpan<PhysicalBinding> bindings, int views, int samplers, bool render)
        {
            var ranges = new D3D12_DESCRIPTOR_RANGE[bindings.Length];
            int view = 0, sampler = 0;
            foreach (var binding in bindings) {
                var isSampler = binding.Register == RegisterClass.Sampler;
                var offset = isSampler ? sampler++ : view++;
                ranges[(isSampler ? views : 0) + offset] = new() {
                    RangeType = binding.Register switch {
                        RegisterClass.ShaderResource => D3D12_DESCRIPTOR_RANGE_TYPE_SRV,
                        RegisterClass.UnorderedAccess => D3D12_DESCRIPTOR_RANGE_TYPE_UAV,
                        RegisterClass.ConstantBuffer => D3D12_DESCRIPTOR_RANGE_TYPE_CBV,
                        RegisterClass.Sampler => D3D12_DESCRIPTOR_RANGE_TYPE_SAMPLER,
                        _ => throw new ArgumentException("Missing DXIL register class.")
                    },
                    NumDescriptors = 1,
                    BaseShaderRegister = binding.Index,
                    RegisterSpace = binding.Group,
                    OffsetInDescriptorsFromTableStart = (uint)offset
                };
            }
            fixed (D3D12_DESCRIPTOR_RANGE* start = ranges) {
                var parameters = stackalloc D3D12_ROOT_PARAMETER[3];
                var desc = new D3D12_ROOT_SIGNATURE_DESC { pParameters = parameters };
                if (render) parameters[desc.NumParameters++] = new() {
                    ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS,
                    ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_VERTEX,
                    Data = new() { Constants = new() { RegisterSpace = 1, Num32BitValues = 2 } }
                };
                if (views > 0) parameters[desc.NumParameters++] = Table(start, views);
                if (samplers > 0) parameters[desc.NumParameters++] = Table(start + views, samplers);
                return Dx12.CreateRootSignature(device, in desc);
            }

            static D3D12_ROOT_PARAMETER Table(D3D12_DESCRIPTOR_RANGE* ranges, int count) => new() {
                ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE,
                Data = new() { DescriptorTable = new() { pDescriptorRanges = ranges, NumDescriptorRanges = (uint)count } }
            };
        }

        private static D3D12_GRAPHICS_PIPELINE_STATE_DESC RenderState(Format color)
        {
            var desc = new D3D12_GRAPHICS_PIPELINE_STATE_DESC {
                SampleMask = uint.MaxValue,
                SampleDesc = new() { Count = 1 },
                NumRenderTargets = 1,
                PrimitiveTopologyType = D3D12_PRIMITIVE_TOPOLOGY_TYPE.D3D12_PRIMITIVE_TOPOLOGY_TYPE_TRIANGLE,
                RasterizerState = new() {
                    FillMode = D3D12_FILL_MODE.D3D12_FILL_MODE_SOLID,
                    CullMode = D3D12_CULL_MODE.D3D12_CULL_MODE_NONE,
                    FrontCounterClockwise = 1,
                    DepthClipEnable = 1
                }
            };
            desc.RTVFormats[0] = ViewFormat(color);
            desc.BlendState.RenderTarget[0] = new() {
                SrcBlend = D3D12_BLEND.D3D12_BLEND_ONE,
                DestBlend = D3D12_BLEND.D3D12_BLEND_ZERO,
                BlendOp = D3D12_BLEND_OP.D3D12_BLEND_OP_ADD,
                SrcBlendAlpha = D3D12_BLEND.D3D12_BLEND_ONE,
                DestBlendAlpha = D3D12_BLEND.D3D12_BLEND_ZERO,
                BlendOpAlpha = D3D12_BLEND_OP.D3D12_BLEND_OP_ADD,
                RenderTargetWriteMask = (byte)D3D12_COLOR_WRITE_ENABLE.D3D12_COLOR_WRITE_ENABLE_ALL
            };
            return desc;
        }

        public override IDisposable? Bind(Commands commands, ReadOnlySpan<BoundResource> resources, RenderTarget? target)
        {
            var allocation = new Descriptors(_device);
            try {
                Dx12.SetPipelineState(commands, _state);
                if (target is { } draw) {
                    Dx12.SetGraphicsRootSignature(commands, _signature);
                    var desc = _device.GetTextureDesc(draw.Color.Id);
                    var range = draw.Color.Range;
                    var subresource = range.FirstLayer * desc.Mips + range.FirstMip;
                    _states.Add((_device.GetTexture(draw.Color.Id), subresource), D3D12_RESOURCE_STATE_RENDER_TARGET);
                }
                else Dx12.SetComputeRootSignature(commands, _signature);

                allocation.Bind(commands, resources, target.HasValue, _views, _samplers, _states);
                foreach (var (key, state) in _states)
                    Dx12.Transition(commands, key.Resource, D3D12_RESOURCE_STATE_COMMON, state, key.Subresource);
                if (target is { } render) {
                    allocation.BeginRender(commands, render);
                    _device._portableDraw = true;
                }
                return allocation;
            }
            catch {
                _states.Clear();
                allocation.Dispose();
                throw;
            }
        }

        public override void End(Commands commands)
        {
            _device._portableDraw = false;
            try {
                foreach (var (key, state) in _states)
                    Dx12.Transition(commands, key.Resource, state, D3D12_RESOURCE_STATE_COMMON, key.Subresource);
            }
            finally {
                _states.Clear();
            }
        }

        public override void Dispose()
        {
            _state.Dispose();
            _signature.Dispose();
        }
    }
}
