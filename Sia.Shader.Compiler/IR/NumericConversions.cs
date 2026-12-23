using System.Numerics;

namespace Sia.Shader.Compiler.Translation.IR;

internal static class NumericConversions
{
    internal static (double Minimum, double Maximum) IntegerFloatBounds(ShaderType.Scalar source, ShaderType.Scalar target)
    {
        var bits = target.Width * 8;
        var maximum = (BigInteger.One << (target.Kind == ScalarKind.Uint ? bits : bits - 1)) - 1;
        var minimum = target.Kind == ScalarKind.Uint ? 0 : -Math.Pow(2, bits - 1);
        var upper = source.Width switch {
            2 => (double)(Half)(double)maximum,
            4 => (double)(float)maximum,
            8 => (double)maximum,
            _ => throw new ShaderException(DiagnosticStage.Validation, "Unsupported floating-point width.")
        };
        if (double.IsPositiveInfinity(upper)) upper = (double)Half.MaxValue;
        if (new BigInteger(upper) > maximum)
            upper = source.Width switch { 2 => (double)Half.BitDecrement((Half)upper), 4 => MathF.BitDecrement((float)upper), _ => Math.BitDecrement(upper) };
        if (source.Width == 2) minimum = Math.Max(minimum, (double)Half.MinValue);
        return (minimum, upper);
    }

    internal static object FloatValue(double value, ShaderType.Scalar type) => type.Width switch {
        2 => (object)(Half)value,
        4 => (float)value,
        _ => value
    };
}
