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
        private readonly Dictionary<uint, uint> _nullConstants = [];
        private uint NullConstant(uint type)
        {
            if (_nullConstants.TryGetValue(type, out var existing)) return existing;
            var original = _definitions.Values.FirstOrDefault(i => (Op)i.Opcode == Op.ConstantNull && i.Operands[0] == type);
            var result = original?.Operands[1] ?? Id();
            if (original is null) _addedConstants.Add(new((ushort)Op.ConstantNull, [type, result]));
            _nullConstants.Add(type, result); return result;
        }
    }
}
