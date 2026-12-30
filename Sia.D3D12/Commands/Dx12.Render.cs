namespace Sia.D3D12;

public static unsafe partial class Dx12
{
    public static void SetGraphicsRootSignature(
        ComPtr<ID3D12GraphicsCommandList> commands,
        ComPtr<ID3D12RootSignature> signature)
    {
        using var list = commands.Borrow();
        using var root = signature.Borrow();
        list.Pointer->SetGraphicsRootSignature(root.Pointer);
    }

    public static void PushGraphicsConstants<T>(
        ComPtr<ID3D12GraphicsCommandList> commands,
        uint index,
        in T value,
        uint dwordOffset = 0) where T : unmanaged
    {
        using var list = commands.Borrow();
        var count = ConstantCount<T>(dwordOffset);
        fixed (T* data = &value) {
            list.Pointer->SetGraphicsRoot32BitConstants(index, count, data, dwordOffset);
        }
    }

    public static void SetPrimitiveTopology(
        ComPtr<ID3D12GraphicsCommandList> commands,
        D3D_PRIMITIVE_TOPOLOGY topology)
    {
        using var list = commands.Borrow();
        list.Pointer->IASetPrimitiveTopology(topology);
    }

    public static void SetVertexBuffers(
        ComPtr<ID3D12GraphicsCommandList> commands,
        scoped ReadOnlySpan<D3D12_VERTEX_BUFFER_VIEW> buffers,
        uint firstSlot = 0)
    {
        using var list = commands.Borrow();
        fixed (D3D12_VERTEX_BUFFER_VIEW* views = buffers) {
            list.Pointer->IASetVertexBuffers(firstSlot, (uint)buffers.Length, views);
        }
    }

    public static void SetIndexBuffer(
        ComPtr<ID3D12GraphicsCommandList> commands,
        in D3D12_INDEX_BUFFER_VIEW buffer)
    {
        using var list = commands.Borrow();
        fixed (D3D12_INDEX_BUFFER_VIEW* view = &buffer) {
            list.Pointer->IASetIndexBuffer(view);
        }
    }

    public static void SetViewports(
        ComPtr<ID3D12GraphicsCommandList> commands,
        scoped ReadOnlySpan<D3D12_VIEWPORT> viewports)
    {
        using var list = commands.Borrow();
        fixed (D3D12_VIEWPORT* data = viewports) {
            list.Pointer->RSSetViewports((uint)viewports.Length, data);
        }
    }

    public static void SetScissorRects(
        ComPtr<ID3D12GraphicsCommandList> commands,
        scoped ReadOnlySpan<D3D12_RECT> rectangles)
    {
        using var list = commands.Borrow();
        fixed (D3D12_RECT* rects = rectangles) {
            list.Pointer->RSSetScissorRects((uint)rectangles.Length, rects);
        }
    }

    public static void SetRenderTargets(
        ComPtr<ID3D12GraphicsCommandList> commands,
        scoped ReadOnlySpan<D3D12_CPU_DESCRIPTOR_HANDLE> targets,
        D3D12_CPU_DESCRIPTOR_HANDLE depthStencil = default)
    {
        if (targets.Length > 8) throw new ArgumentOutOfRangeException(nameof(targets));
        using var list = commands.Borrow();
        fixed (D3D12_CPU_DESCRIPTOR_HANDLE* data = targets) {
            list.Pointer->OMSetRenderTargets((uint)targets.Length, data, 0, depthStencil.ptr != 0 ? &depthStencil : null);
        }
    }

    public static void ClearRenderTargetView(
        ComPtr<ID3D12GraphicsCommandList> commands,
        D3D12_CPU_DESCRIPTOR_HANDLE target,
        float red, float green, float blue, float alpha = 1,
        scoped ReadOnlySpan<D3D12_RECT> rectangles = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(target.ptr);
        using var list = commands.Borrow();
        var color = stackalloc float[4] { red, green, blue, alpha };
        fixed (D3D12_RECT* rects = rectangles) {
            list.Pointer->ClearRenderTargetView(target, color, (uint)rectangles.Length, rects);
        }
    }

    public static void Draw(
        ComPtr<ID3D12GraphicsCommandList> commands,
        uint vertexCount,
        uint instanceCount = 1,
        uint firstVertex = 0,
        uint firstInstance = 0)
    {
        using var list = commands.Borrow();
        list.Pointer->DrawInstanced(vertexCount, instanceCount, firstVertex, firstInstance);
    }

    public static void DrawIndexed(
        ComPtr<ID3D12GraphicsCommandList> commands,
        uint indexCount,
        uint instanceCount = 1,
        uint firstIndex = 0,
        int baseVertex = 0,
        uint firstInstance = 0)
    {
        using var list = commands.Borrow();
        list.Pointer->DrawIndexedInstanced(indexCount, instanceCount, firstIndex, baseVertex, firstInstance);
    }
}
