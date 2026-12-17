using Sia.Shader.Compiler.Model;

namespace Sia.Shader.Compiler.Legalization;

public sealed record ShaderResourceLegalization(
    int ParameterPosition,
    KernelParameterKind SourceKind,
    KernelParameterKind TargetKind,
    string StrategyId);
