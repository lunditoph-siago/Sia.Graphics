using Sia.Shader.Compiler.Model;

namespace Sia.Shader.Compiler.Legalization;

public sealed record ShaderLegalizationPlan(
    ShaderKernel Kernel,
    IReadOnlyList<ShaderResourceLegalization> Resources)
{
    public IReadOnlyList<string> StrategyIds => Resources
        .Select(static resource => resource.StrategyId)
        .Distinct(StringComparer.Ordinal)
        .Order(StringComparer.Ordinal)
        .ToArray();
}
