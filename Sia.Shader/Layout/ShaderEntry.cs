namespace Sia.Shader.Layout;

public readonly record struct WorkgroupSize(uint X, uint Y, uint Z);

public readonly record struct ShaderEntry(string Name, ShaderStage Stage, WorkgroupSize? Workgroup);
