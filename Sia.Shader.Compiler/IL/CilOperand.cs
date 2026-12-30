namespace Sia.Shader.Compiler.IL;

public abstract record CilOperand
{
    private CilOperand()
    {
    }

    public static implicit operator CilOperand(int value) =>
        new Int32(value);

    public static implicit operator CilOperand(long value) =>
        new Int64(value);

    public static implicit operator CilOperand(float value) =>
        new Float32(value);

    public static implicit operator CilOperand(double value) =>
        new Float64(value);

    public static implicit operator CilOperand(int[] targets) =>
        new SwitchTargets(targets);

    public int GetInt32(int offset) => this switch {
        Int32(var value) => value,
        _ => throw Unexpected("Int32", offset)
    };

    public float GetSingle(int offset) => this switch {
        Float32(var value) => value,
        _ => throw Unexpected("Single", offset)
    };

    public int[] GetSwitchTargets(int offset) => SwitchTargets.Read(this, offset).ToArray();

    public sealed record None : CilOperand
    {
        public static None Instance { get; } = new();

        private None()
        {
        }
    }

    public sealed record Int32(int Value) : CilOperand;

    public sealed record Int64(long Value) : CilOperand;

    public sealed record Float32(float Value) : CilOperand;

    public sealed record Float64(double Value) : CilOperand;

    public sealed record SwitchTargets : CilOperand
    {
        private readonly int[] _offsets;

        public SwitchTargets(int[] value)
        {
            ArgumentNullException.ThrowIfNull(value);
            _offsets = value;
        }

        public int[] Value => _offsets.AsSpan().ToArray();

        internal static ReadOnlySpan<int> Read(CilOperand operand, int offset)
            => operand is SwitchTargets targets ? targets._offsets : throw Unexpected("switch targets", offset);
    }

    private static InvalidDataException Unexpected(string expected, int offset) =>
        new($"Expected {expected} operand at IL_{offset:x4}.");
}
