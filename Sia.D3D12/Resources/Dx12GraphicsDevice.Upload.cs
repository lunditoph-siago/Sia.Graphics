namespace Sia.D3D12;

public sealed partial class Dx12GraphicsDevice
{
    private sealed unsafe partial class Submission
    {
        private const uint k_UploadSize = 64 * 1024;
        private readonly List<UploadPage> _uploads = [];
        private int _page;
        private uint _offset;

        private sealed class UploadPage : IDisposable
        {
            public readonly ComPtr<ID3D12Resource> Buffer;
            public readonly byte* Data;
            public readonly ulong Address;

            public UploadPage(ComPtr<ID3D12Device> device)
            {
                Buffer = Dx12.CreateBuffer(device, k_UploadSize, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_UPLOAD);
                try {
                    using var buffer = Buffer.Borrow();
                    Address = buffer.Pointer->GetGPUVirtualAddress();
                    var empty = default(D3D12_RANGE);
                    void* mapped;
                    Dx12.Check(buffer.Pointer->Map(0, &empty, &mapped));
                    Data = (byte*)mapped;
                }
                catch {
                    Buffer.Dispose();
                    throw;
                }
            }

            public void Dispose()
            {
                using (var buffer = Buffer.Borrow()) buffer.Pointer->Unmap(0, null);
                Buffer.Dispose();
            }
        }

        // Only CBVs need a 256-byte aligned start and size. Copies use the portable four-byte range.
        private (UploadPage Page, uint Offset, uint Size) WritePage(ReadOnlySpan<byte> data, uint alignment)
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)data.Length, k_UploadSize);
            var mask = alignment - 1;
            var offset = (_offset + mask) & ~mask;
            var size = ((uint)data.Length + mask) & ~mask;
            if (size > k_UploadSize - offset) {
                _page++;
                offset = 0;
            }
            if (_page == _uploads.Count) _uploads.Add(new UploadPage(_device.Device));
            var page = _uploads[_page];
            data.CopyTo(new Span<byte>(page.Data + offset, data.Length));
            _offset = offset + size;
            return (page, offset, size);
        }

        public (ComPtr<ID3D12Resource> Buffer, uint Offset) Upload(ReadOnlySpan<byte> data)
        {
            if (data.Length <= k_UploadSize) {
                var (page, offset, _) = WritePage(data, 4);
                return (page.Buffer, offset);
            }
            // Release large one-off uploads when this submission retires.
            var upload = Own(Dx12.CreateBuffer(_device.Device, (ulong)data.Length, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_UPLOAD));
            Dx12.WriteBuffer(upload, data);
            return (upload, 0);
        }
    }
}
