using System.Reflection.Emit;

namespace Sia.Shader.Compiler.IL;

public sealed record CilInstruction(
    int Offset,
    OpCode OpCode,
    CilOperand Operand,
    int Size)
{
    public int EndOffset => Offset + Size;

    internal int VariableIndex => OpCode.Name is [.., '.', >= '0' and <= '3' and var digit]
        ? digit - '0' : Operand.GetInt32(Offset);
}
