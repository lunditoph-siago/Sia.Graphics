namespace Sia.Shader.Compiler.Spirv;

public static partial class SpirvReader
{
    private sealed partial class Reader
    {
        private static bool IsNullPointer(Translation.IR.Expression expression) => expression switch {
            Translation.IR.Expression.Construct { Type: Translation.IR.ShaderType.Pointer, Components.Count: 0 } => true,
            Translation.IR.Expression.Unary { Operator: "&" or "*" } u => IsNullPointer(u.Operand),
            Translation.IR.Expression.Access a => IsNullPointer(a.Base),
            Translation.IR.Expression.Member m => IsNullPointer(m.Base),
            Translation.IR.Expression.Select s => IsNullPointer(s.Accept) && IsNullPointer(s.Reject),
            _ => false
        };
    }
    private sealed partial class PointerPhiLowering
    {
        private readonly Dictionary<uint, uint> nullConstants = [];
        private uint NullConstant(uint type)
        {
            if (nullConstants.TryGetValue(type, out uint existing)) return existing;
            var original = definitions.Values.FirstOrDefault(i => (Op)i.Opcode == Op.ConstantNull && i.Operands[0] == type);
            uint result = original?.Operands[1] ?? Id();
            if (original is null) addedConstants.Add(new((ushort)Op.ConstantNull, [type, result]));
            nullConstants.Add(type, result); return result;
        }
    }
}
