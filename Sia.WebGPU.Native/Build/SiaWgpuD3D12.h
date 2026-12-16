// Clang sees portable C declarations. The native build expands the ownership tags.
struct ID3D12Device;
struct ID3D12Resource;

#define SIA_WGPU_BORROW_DEVICE(getter)
#define SIA_WGPU_IMPORT_BUFFER(descriptor)

SIA_WGPU_BORROW_DEVICE(GetD3D12Device)
struct ID3D12Device* siaWgpuGetD3D12Device(WGPUDevice device);

SIA_WGPU_IMPORT_BUFFER(SharedBufferMemoryD3D12ResourceDescriptor)
WGPUSharedBufferMemory siaWgpuImportD3D12Resource(
    WGPUDevice device,
    struct ID3D12Resource* resource);
