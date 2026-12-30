namespace Sia.Shader.Compiler.Spirv;

public sealed record SpirvImageAccess(uint Flags, uint? AvailableScope = null, uint? VisibleScope = null)
{
    internal const uint k_SupportedFlags = 0x7f00;
}
