namespace Sia.Shader.Compiler.Spirv;

public sealed record SpirvBarrierMemory(uint Scope, uint Semantics, uint? ExecutionScope = null);
