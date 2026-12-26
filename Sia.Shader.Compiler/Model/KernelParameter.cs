using Sia.Shader.Compiler.Legalization;

namespace Sia.Shader.Compiler.Model;

public sealed record KernelParameter(
    string Name,
    int Position,
    KernelParameterKind Kind,
    ShaderScalarType ScalarType,
    PhysicalStructLayout? PhysicalLayout = null,
    StageIoLayout? StageIoLayout = null,
    int? BufferLength = null)
{
    internal string? EnumType { get; init; }

    public bool IsResource => Kind is not (
        KernelParameterKind.StageInput or
        KernelParameterKind.PushConstant or
        KernelParameterKind.WorkgroupMemory);
}
