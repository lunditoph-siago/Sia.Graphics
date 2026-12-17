using System.Reflection.Emit;

namespace Sia.Shader.Compiler.IL;

public sealed record CilInstruction(
    int Offset,
    OpCode OpCode,
    CilOperand Operand,
    int Size)
{
    public int EndOffset => Offset + Size;
}
