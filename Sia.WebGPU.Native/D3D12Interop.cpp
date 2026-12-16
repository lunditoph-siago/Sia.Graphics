#define NOMINMAX
#define WIN32_LEAN_AND_MEAN
#include <dawn/native/D3D12Backend.h>

// Dawn exposes the native device and the resource chain only through C++ ComPtr types.
extern "C" __declspec(dllexport) ID3D12Device* siaWgpuGetD3D12Device(WGPUDevice device) {
    wgpu::AdapterInfo info;
    if (wgpu::Device(device).GetAdapterInfo(&info) != wgpu::Status::Success ||
        info.backendType != wgpu::BackendType::D3D12) {
        return nullptr;
    }

    return dawn::native::d3d12::GetD3D12Device(device).Get();
}

extern "C" __declspec(dllexport) WGPUSharedBufferMemory siaWgpuImportD3D12Resource(
    WGPUDevice device,
    ID3D12Resource* resource) {
    dawn::native::d3d12::SharedBufferMemoryD3D12ResourceDescriptor resourceDescriptor;
    resourceDescriptor.resource = resource;

    wgpu::SharedBufferMemoryDescriptor descriptor;
    descriptor.nextInChain = &resourceDescriptor;
    return wgpu::Device(device).ImportSharedBufferMemory(&descriptor).MoveToCHandle();
}
