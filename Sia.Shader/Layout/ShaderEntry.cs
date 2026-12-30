namespace Sia.Shader.Layout;

public readonly record struct WorkgroupSize(uint X, uint Y = 1, uint Z = 1);

public readonly record struct ShaderEntry(
    string Name,
    ShaderStage Stage,
    WorkgroupSize? Workgroup);
