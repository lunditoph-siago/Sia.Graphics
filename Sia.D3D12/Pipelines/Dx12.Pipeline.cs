namespace Sia.D3D12;

public static unsafe partial class Dx12
{
    public static ComPtr<ID3D12RootSignature> CreateRootSignature(
        ComPtr<ID3D12Device> device,
        in D3D12_ROOT_SIGNATURE_DESC descriptor,
        uint nodeMask = 0)
    {
        ID3D10Blob* signature = null;
        ID3D10Blob* errors = null;
        try {
            fixed (D3D12_ROOT_SIGNATURE_DESC* desc = &descriptor) {
                var result = D3D12Unsafe.D3D12SerializeRootSignature(desc,
                    D3D_ROOT_SIGNATURE_VERSION.D3D_ROOT_SIGNATURE_VERSION_1_0, &signature, &errors);
                if (result < 0 && errors != null)
                    throw new ArgumentException(System.Text.Encoding.UTF8.GetString(Bytes(errors)).TrimEnd('\0'), nameof(descriptor));
                Check(result);
            }
            return CreateRootSignature(device, Bytes(signature), nodeMask);
        }
        finally {
            if (errors != null) errors->Release();
            if (signature != null) signature->Release();
        }

        static ReadOnlySpan<byte> Bytes(ID3D10Blob* blob)
            => new(blob->GetBufferPointer(), checked((int)blob->GetBufferSize()));
    }

    public static ComPtr<ID3D12RootSignature> CreateRootSignature(
        ComPtr<ID3D12Device> device,
        scoped ReadOnlySpan<byte> blob,
        uint nodeMask = 0)
    {
        if (blob.IsEmpty) throw new ArgumentException("Expected a serialized root signature.", nameof(blob));
        using var source = device.Borrow();
        var iid = ID3D12RootSignature.Iid;
        void* signature;
        fixed (byte* data = blob) {
            Check(source.Pointer->CreateRootSignature(nodeMask, data, (nuint)blob.Length, &iid, &signature));
        }
        return ComPtr<ID3D12RootSignature>.Attach((ID3D12RootSignature*)signature);
    }

    public static ComPtr<ID3D12PipelineState> CreateComputePipeline(
        ComPtr<ID3D12Device> device,
        ComPtr<ID3D12RootSignature> signature,
        scoped ReadOnlySpan<byte> bytecode)
    {
        if (bytecode.IsEmpty) throw new ArgumentException("Expected shader bytecode.", nameof(bytecode));
        using var root = signature.Borrow();
        fixed (byte* data = bytecode) {
            var desc = new D3D12_COMPUTE_PIPELINE_STATE_DESC {
                pRootSignature = root.Pointer,
                CS = new() { pShaderBytecode = data, BytecodeLength = (nuint)bytecode.Length }
            };
            return CreateComputePipeline(device, in desc);
        }
    }

    public static ComPtr<ID3D12PipelineState> CreateComputePipeline(
        ComPtr<ID3D12Device> device,
        in D3D12_COMPUTE_PIPELINE_STATE_DESC descriptor)
    {
        using var source = device.Borrow();
        var iid = ID3D12PipelineState.Iid;
        void* pipeline;
        fixed (D3D12_COMPUTE_PIPELINE_STATE_DESC* desc = &descriptor) {
            Check(source.Pointer->CreateComputePipelineState(desc, &iid, &pipeline));
        }
        return ComPtr<ID3D12PipelineState>.Attach((ID3D12PipelineState*)pipeline);
    }

    public static ComPtr<ID3D12PipelineState> CreateGraphicsPipeline(
        ComPtr<ID3D12Device> device,
        ComPtr<ID3D12RootSignature> signature,
        scoped ReadOnlySpan<byte> vertexShader,
        scoped ReadOnlySpan<byte> pixelShader,
        in D3D12_GRAPHICS_PIPELINE_STATE_DESC descriptor)
    {
        if (vertexShader.IsEmpty) throw new ArgumentException("Expected a vertex shader.", nameof(vertexShader));
        using var root = signature.Borrow();
        fixed (byte* vs = vertexShader, ps = pixelShader) {
            var desc = descriptor;
            desc.pRootSignature = root.Pointer;
            desc.VS = new() { pShaderBytecode = vs, BytecodeLength = (nuint)vertexShader.Length };
            desc.PS = new() { pShaderBytecode = ps, BytecodeLength = (nuint)pixelShader.Length };
            return CreateGraphicsPipeline(device, in desc);
        }
    }

    public static ComPtr<ID3D12PipelineState> CreateGraphicsPipeline(
        ComPtr<ID3D12Device> device,
        in D3D12_GRAPHICS_PIPELINE_STATE_DESC descriptor)
    {
        if (descriptor.NumRenderTargets > 8) throw new ArgumentOutOfRangeException(nameof(descriptor));
        using var source = device.Borrow();
        var iid = ID3D12PipelineState.Iid;
        void* pipeline;
        fixed (D3D12_GRAPHICS_PIPELINE_STATE_DESC* desc = &descriptor) {
            Check(source.Pointer->CreateGraphicsPipelineState(desc, &iid, &pipeline));
        }
        return ComPtr<ID3D12PipelineState>.Attach((ID3D12PipelineState*)pipeline);
    }
}
