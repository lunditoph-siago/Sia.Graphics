namespace Sia.Shader.Compiler.Legalization;

public sealed record PhysicalStructMember(
    int PhysicalIndex,
    int? LogicalFieldIndex,
    int Offset,
    int Alignment,
    int Size)
{
    public PhysicalStructLayout? Structure { get; init; }

    public bool IsPadding => LogicalFieldIndex == null;
}
