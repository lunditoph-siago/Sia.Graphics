namespace Sia.Shader.Compiler.Model;

public enum KernelParameterKind
{
    StageInput,
    SampledTexture2D,
    SampledTexture2DArray,
    Sampler,
    ReadOnlyStorageBuffer,
    UniformBuffer,
    StorageBuffer,
    WorkgroupMemory,
    PushConstant
}
