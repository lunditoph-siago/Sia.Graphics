namespace Sia.Shader.Compiler.Spirv;

public sealed record SpirvAtomicMemory(uint Scope, uint Semantics, uint? UnequalSemantics = null);
