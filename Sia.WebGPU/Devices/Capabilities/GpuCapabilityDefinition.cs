using Sia.Shader.Layout;

namespace Sia.WebGPU;

public sealed record GpuCapabilityDefinition(
    string Id,
    GpuCapabilityKind Kind,
    CapabilityValueKind ValueKind,
    string? ShaderSymbol,
    string? CMember,
    GpuLimitComparison Comparison);
