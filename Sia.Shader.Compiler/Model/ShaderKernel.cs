using Sia.Shader.Compiler.IL;

namespace Sia.Shader.Compiler.Model;

public sealed record ShaderKernel(
    string DeclaringType,
    string Name,
    int MetadataToken,
    ShaderStage Stage,
    WorkgroupSize WorkgroupSize,
    IReadOnlyList<KernelParameter> Parameters,
    StageIoLayout? ReturnLayout,
    CilControlFlowGraph ControlFlowGraph)
{
    public string QualifiedName => $"{DeclaringType}.{Name}";
}
