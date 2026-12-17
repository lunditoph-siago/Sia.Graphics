using Sia.Shader.Compiler.Legalization;
using Sia.Shader.Compiler.Model;

namespace Sia.Spirv.Compiler.LLVM;

internal sealed record LlvmBufferBinding(
    LlvmValueType Type,
    KernelParameterKind Kind,
    int? ElementCount,
    PhysicalStructLayout? PhysicalLayout)
{
    public bool IsUniform => Kind == KernelParameterKind.UniformBuffer;

    public int AddressSpace => IsUniform ? 12 : 11;
}
