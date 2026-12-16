#ifdef _WIN32
#define NOMINMAX
#define WIN32_LEAN_AND_MEAN
#include <dawn/native/D3D12Backend.h>
#define SIA_EXPORT extern "C" __declspec(dllexport)
#else
#define SIA_EXPORT extern "C" __attribute__((visibility("default")))
#endif
#include <dawn/native/DawnNative.h>

// These extension values belong to the SDK linked into this runtime.
SIA_EXPORT int siaWgpuGetBufferFeatures(WGPUAdapter adapter, WGPUFeatureName* features) {
    if (!wgpuAdapterHasFeature(adapter, WGPUFeatureName_ImplicitDeviceSynchronization)) return 0;
    features[0] = WGPUFeatureName_ImplicitDeviceSynchronization;
#ifdef _WIN32
    if (wgpuAdapterHasFeature(adapter, WGPUFeatureName_SharedBufferMemoryD3D12Resource) &&
        wgpuAdapterHasFeature(adapter, WGPUFeatureName_SharedFenceDXGISharedHandle)) {
        features[1] = WGPUFeatureName_SharedBufferMemoryD3D12Resource;
        features[2] = WGPUFeatureName_SharedFenceDXGISharedHandle;
        return 3;
    }
#endif
    return 1;
}

// Dawn can return an error buffer with a synthetic mapped range.
SIA_EXPORT int siaWgpuCanUpload(WGPUDevice device, WGPUBuffer buffer) {
    return wgpuDeviceHasFeature(device, WGPUFeatureName_ImplicitDeviceSynchronization) &&
           !dawn::native::IsDeviceLost(device) &&
           (!buffer || !dawn::native::CheckIsErrorForTesting(buffer));
}

#ifdef _WIN32
SIA_EXPORT ID3D12Device* siaWgpuGetD3D12Device(WGPUDevice device) {
    if (!siaWgpuCanUpload(device, nullptr) ||
        !wgpuDeviceHasFeature(device, WGPUFeatureName_SharedBufferMemoryD3D12Resource) ||
        !wgpuDeviceHasFeature(device, WGPUFeatureName_SharedFenceDXGISharedHandle)) return nullptr;

    wgpu::AdapterInfo info;
    if (wgpu::Device(device).GetAdapterInfo(&info) != wgpu::Status::Success ||
        info.backendType != wgpu::BackendType::D3D12) return nullptr;

    return dawn::native::d3d12::GetD3D12Device(device).Get();
}

SIA_EXPORT WGPUSharedBufferMemory siaWgpuImportD3D12Buffer(
    WGPUDevice device, ID3D12Resource* resource, uint64_t size, WGPUBufferUsage usage, WGPUBuffer* result) {
    auto* native = siaWgpuGetD3D12Device(device);
    if (!native) return nullptr;
    Microsoft::WRL::ComPtr<ID3D12Device> owner;
    if (FAILED(resource->GetDevice(IID_PPV_ARGS(&owner))) || owner.Get() != native) return nullptr;
    auto desc = resource->GetDesc();
    if (desc.Dimension != D3D12_RESOURCE_DIMENSION_BUFFER || desc.Width != size ||
        !(desc.Flags & D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS)) return nullptr;

    dawn::native::d3d12::SharedBufferMemoryD3D12ResourceDescriptor d3d;
    d3d.resource = resource;
    wgpu::SharedBufferMemoryDescriptor memoryDesc;
    memoryDesc.nextInChain = &d3d;
    auto memory = wgpu::Device(device).ImportSharedBufferMemory(&memoryDesc);
    wgpu::SharedBufferMemoryProperties properties;
    wgpu::BufferDescriptor bufferDesc;
    bufferDesc.usage = static_cast<wgpu::BufferUsage>(usage);
    bufferDesc.size = size;
    if (!memory || memory.GetProperties(&properties) != wgpu::Status::Success ||
        properties.size != size || (properties.usage & bufferDesc.usage) != bufferDesc.usage) return nullptr;

    auto buffer = memory.CreateBuffer(&bufferDesc);
    wgpu::SharedBufferMemoryBeginAccessDescriptor begin;
    begin.initialized = true;
    if (!buffer || memory.BeginAccess(buffer, &begin) != wgpu::Status::Success) return nullptr;
    *result = buffer.MoveToCHandle();
    return memory.MoveToCHandle();
}

SIA_EXPORT int siaWgpuEndBufferAccess(WGPUSharedBufferMemory memory, WGPUBuffer buffer) {
    // One-way handoff. No external producer will reuse the resource.
    // The returned state owns the outgoing fences until it goes out of scope.
    auto owner = wgpu::SharedBufferMemory::Acquire(memory);
    wgpu::SharedBufferMemoryEndAccessState end;
    return owner.EndAccess(wgpu::Buffer(buffer), &end) == wgpu::Status::Success;
}
#endif
