using System.Reflection.Metadata;

namespace Sia.Shader.Compiler.Metadata;

internal static class MathBinding
{
    private const string k_MathTypeName = "Sia.Math.math";
    private const string k_FloatTypeName = "System.Single";
    private const string k_IntTypeName = "System.Int32";
    private const string k_UIntTypeName = "System.UInt32";
    private const string k_BoolTypeName = "System.Boolean";

    public static IntrinsicKind? Resolve(
        string declaringType,
        string name,
        MethodSignature<KernelType> signature)
    {
        if (TryGetVectorShape(declaringType, out _, out _) ||
            TryGetMatrixShape(declaringType, out _, out _)) {
            return ResolveValueMember(declaringType, name, signature);
        }
        if (declaringType == k_MathTypeName) {
            return ResolveMathFunction(name, signature);
        }
        // Only the estimate permits either fused or separate rounding on the GPU.
        if (declaringType == k_FloatTypeName && name == nameof(float.MultiplyAddEstimate)
            && !signature.Header.IsInstance && signature.GenericParameterCount == 0
            && signature.ReturnType is { Name: k_FloatTypeName, IsByReference: false }
            && IsParams(signature.ParameterTypes, k_FloatTypeName, k_FloatTypeName, k_FloatTypeName)) {
            return IntrinsicKind.MultiplyAddEstimate;
        }
        return null;
    }

    private static IntrinsicKind? ResolveValueMember(
        string declaringType,
        string name,
        MethodSignature<KernelType> signature)
    {
        var parameters = signature.ParameterTypes;
        if (name == ".ctor") {
            return IsSupportedConstructor(declaringType, parameters)
                ? IntrinsicKind.MathConstruct
                : null;
        }
        if (!signature.Header.IsInstance) {
            return name switch {
                "op_Addition" when IsArithmeticShape(declaringType, parameters) => IntrinsicKind.MathAdd,
                "op_Subtraction" when IsArithmeticShape(declaringType, parameters) => IntrinsicKind.MathSubtract,
                "op_UnaryNegation" when IsSignedArithmeticType(declaringType) &&
                    IsParams(parameters, declaringType) => IntrinsicKind.MathNegate,
                "op_Multiply" when IsArithmeticShape(declaringType, parameters) => IntrinsicKind.MathMultiply,
                "op_Division" when IsArithmeticShape(declaringType, parameters) => IntrinsicKind.MathDivide,
                _ => null
            };
        }
        if (parameters.Length != 0) {
            return null;
        }
        return name is "get_x" or "get_y" or "get_z" or "get_w"
            ? IntrinsicKind.MathGetComponent
            : null;
    }

    private static IntrinsicKind? ResolveMathFunction(
        string name,
        MethodSignature<KernelType> signature)
    {
        var parameters = signature.ParameterTypes;
        if (TryGetVectorShape(signature.ReturnType.Name, out _, out _) ||
            TryGetMatrixShape(signature.ReturnType.Name, out _, out _)) {
            if (name == signature.ReturnType.Name["Sia.Math.".Length..] &&
                IsSupportedConstructor(signature.ReturnType.Name, parameters)) {
                return IntrinsicKind.MathConstruct;
            }
        }
        return name switch {
            "asfloat" when IsBitcast(signature, k_FloatTypeName, k_UIntTypeName) => IntrinsicKind.AsFloat,
            "asuint" when IsBitcast(signature, k_UIntTypeName, k_FloatTypeName) => IntrinsicKind.AsUInt,
            "f16tof32" when IsF16ToF32(parameters, signature.ReturnType.Name) => IntrinsicKind.UnpackHalf,
            "sqrt" when IsSameFloatShape(parameters, 1) => IntrinsicKind.Sqrt,
            "sin" when IsSameFloatShape(parameters, 1) => IntrinsicKind.Sin,
            "cos" when IsSameFloatShape(parameters, 1) => IntrinsicKind.Cos,
            "pow" when IsSameFloatShape(parameters, 2) => IntrinsicKind.Pow,
            "abs" when IsSameFloatShape(parameters, 1) => IntrinsicKind.Abs,
            "floor" when IsSameFloatShape(parameters, 1) => IntrinsicKind.Floor,
            "rsqrt" when IsSameFloatShape(parameters, 1) => IntrinsicKind.InverseSqrt,
            "min" when IsSameFloatShape(parameters, 2) => IntrinsicKind.MathMin,
            "max" when IsSameFloatShape(parameters, 2) => IntrinsicKind.MathMax,
            "clamp" when IsSameFloatShape(parameters, 3) => IntrinsicKind.MathClamp,
            "saturate" when IsSameFloatShape(parameters, 1) => IntrinsicKind.MathSaturate,
            "select" when IsSelect(parameters, signature.ReturnType.Name) => IntrinsicKind.Select,
            "dot" when IsSameVectorShape(parameters, 2) => IntrinsicKind.MathDot,
            "cross" when IsParams(parameters, "Sia.Math.float3", "Sia.Math.float3") => IntrinsicKind.MathCross,
            "normalize" when IsSameVectorShape(parameters, 1) => IntrinsicKind.MathNormalize,
            "reflect" when IsSameVectorShape(parameters, 2) => IntrinsicKind.MathReflect,
            "any" when IsBooleanVector(parameters) => IntrinsicKind.MathAny,
            "all" when IsBooleanVector(parameters) => IntrinsicKind.MathAll,
            "mul" when IsSupportedMul(parameters, signature.ReturnType.Name) => IntrinsicKind.MathMul,
            "transpose" when parameters.Length == 1 &&
                TryGetMatrixShape(parameters[0].Name, out _, out _) => IntrinsicKind.MathTranspose,
            _ => null
        };
    }

    private static bool IsSupportedConstructor(
        string typeName,
        IReadOnlyList<KernelType> parameters)
    {
        if (TryGetVectorShape(typeName, out var scalarType, out var length)) {
            return IsParams(parameters, Enumerable.Repeat(scalarType, length).ToArray()) ||
                IsParams(parameters, scalarType);
        }
        if (!TryGetMatrixShape(typeName, out var rows, out var columns)) {
            return false;
        }
        var columnType = $"Sia.Math.float{rows}";
        return IsParams(parameters, Enumerable.Repeat(columnType, columns).ToArray()) ||
            IsParams(parameters, Enumerable.Repeat(k_FloatTypeName, rows * columns).ToArray()) ||
            IsParams(parameters, k_FloatTypeName);
    }

    private static bool IsArithmeticShape(string typeName, IReadOnlyList<KernelType> parameters)
    {
        if (TryGetMatrixShape(typeName, out _, out _)) {
            return IsParams(parameters, typeName, typeName) ||
                IsParams(parameters, typeName, k_FloatTypeName) ||
                IsParams(parameters, k_FloatTypeName, typeName);
        }
        return TryGetVectorShape(typeName, out var scalarType, out _) &&
            scalarType != k_BoolTypeName &&
            (IsParams(parameters, typeName, typeName) ||
             IsParams(parameters, typeName, scalarType) ||
             IsParams(parameters, scalarType, typeName));
    }

    private static bool IsSignedArithmeticType(string typeName) =>
        TryGetMatrixShape(typeName, out _, out _) ||
        TryGetVectorShape(typeName, out var scalarType, out _) &&
        scalarType is k_FloatTypeName or k_IntTypeName;

    private static bool IsSameFloatShape(IReadOnlyList<KernelType> parameters, int count)
    {
        if (parameters.Count != count) {
            return false;
        }
        var name = parameters[0].Name;
        if (name != k_FloatTypeName && !TryGetFloatVectorLength(name, out _)) {
            return false;
        }
        return parameters.All(parameter => parameter.Name == name);
    }

    private static bool IsSameVectorShape(IReadOnlyList<KernelType> parameters, int count) =>
        parameters.Count == count &&
        TryGetFloatVectorLength(parameters[0].Name, out _) &&
        parameters.All(parameter => parameter.Name == parameters[0].Name);

    private static bool IsBooleanVector(IReadOnlyList<KernelType> parameters) =>
        parameters.Count == 1 &&
        TryGetVectorShape(parameters[0].Name, out var scalarType, out _) &&
        scalarType == k_BoolTypeName;

    private static bool IsBitcast(MethodSignature<KernelType> signature, string target, string source)
    {
        if (signature.Header.IsInstance || signature.GenericParameterCount != 0 || signature.ReturnType.IsByReference ||
            signature.ParameterTypes is not [{ IsByReference: false } input]) {
            return false;
        }
        var result = signature.ReturnType.Name;
        if (result == target) {
            return input.Name == source || input.Name == k_IntTypeName;
        }
        return TryGetVectorShape(result, out var resultScalar, out var resultLength) &&
            resultScalar == target && TryGetVectorShape(input.Name, out var inputScalar, out var inputLength) &&
            (inputScalar == source || inputScalar == k_IntTypeName) && inputLength == resultLength;
    }

    private static bool IsF16ToF32(IReadOnlyList<KernelType> parameters, string returnType)
    {
        if (parameters.Count != 1) {
            return false;
        }
        if (returnType == k_FloatTypeName) {
            return parameters[0].Name == k_UIntTypeName;
        }
        return TryGetVectorShape(returnType, out var resultScalar, out var resultLength) &&
            resultScalar == k_FloatTypeName &&
            TryGetVectorShape(parameters[0].Name, out var inputScalar, out var inputLength) &&
            inputScalar == k_UIntTypeName && inputLength == resultLength;
    }

    private static bool IsSelect(IReadOnlyList<KernelType> parameters, string returnType)
    {
        if (parameters.Count != 3 || parameters[0].Name != returnType ||
            parameters[1].Name != returnType) {
            return false;
        }
        if (returnType is k_BoolTypeName or k_IntTypeName or k_UIntTypeName or k_FloatTypeName) {
            return parameters[2].Name == k_BoolTypeName;
        }
        if (!TryGetVectorShape(returnType, out _, out var length)) {
            return false;
        }
        return parameters[2].Name == k_BoolTypeName ||
            TryGetVectorShape(parameters[2].Name, out var conditionScalar, out var conditionLength) &&
            conditionScalar == k_BoolTypeName && conditionLength == length;
    }

    private static bool IsSupportedMul(IReadOnlyList<KernelType> parameters, string returnType)
    {
        if (parameters.Count != 2) {
            return false;
        }
        var left = parameters[0].Name;
        var right = parameters[1].Name;
        return (TryGetMatrixShape(left, out _, out _) || TryGetFloatVectorLength(left, out _)) &&
            (TryGetMatrixShape(right, out _, out _) || TryGetFloatVectorLength(right, out _)) &&
            (TryGetMatrixShape(returnType, out _, out _) || TryGetFloatVectorLength(returnType, out _));
    }

    private static bool TryGetFloatVectorLength(string typeName, out int length)
    {
        var result = TryGetVectorShape(typeName, out var scalarType, out length);
        return result && scalarType == k_FloatTypeName;
    }

    private static bool TryGetVectorShape(
        string typeName,
        out string scalarType,
        out int length)
    {
        scalarType = typeName.StartsWith("Sia.Math.bool", StringComparison.Ordinal) ? k_BoolTypeName :
            typeName.StartsWith("Sia.Math.int", StringComparison.Ordinal) ? k_IntTypeName :
            typeName.StartsWith("Sia.Math.uint", StringComparison.Ordinal) ? k_UIntTypeName :
            typeName.StartsWith("Sia.Math.float", StringComparison.Ordinal) ? k_FloatTypeName : string.Empty;
        length = typeName.Length > "Sia.Math.".Length ? typeName[^1] - '0' : 0;
        return scalarType.Length != 0 && length is >= 2 and <= 4 &&
            typeName == $"Sia.Math.{GetVectorPrefix(scalarType)}{length}";
    }

    private static string GetVectorPrefix(string scalarType) => scalarType switch {
        k_BoolTypeName => "bool",
        k_IntTypeName => "int",
        k_UIntTypeName => "uint",
        k_FloatTypeName => "float",
        _ => throw new ArgumentOutOfRangeException(nameof(scalarType))
    };

    private static bool TryGetMatrixShape(string typeName, out int rows, out int columns)
    {
        rows = 0;
        columns = 0;
        if (typeName.Length != "Sia.Math.float2x2".Length ||
            !typeName.StartsWith("Sia.Math.float", StringComparison.Ordinal)) {
            return false;
        }
        rows = typeName[^3] - '0';
        columns = typeName[^1] - '0';
        return rows is >= 2 and <= 4 && columns is >= 2 and <= 4;
    }

    private static bool IsParams(
        IReadOnlyList<KernelType> parameters,
        params ReadOnlySpan<string> expectedNames)
    {
        if (parameters.Count != expectedNames.Length) {
            return false;
        }
        for (var index = 0; index < expectedNames.Length; index++) {
            if (parameters[index].Name != expectedNames[index]) {
                return false;
            }
        }
        return true;
    }
}
