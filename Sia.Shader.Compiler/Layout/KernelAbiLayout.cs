using System.Collections.Immutable;
using Sia.Shader.Compiler.Model;

namespace Sia.Shader.Compiler.Legalization;

public sealed class KernelAbiLayout
{
    public const int DescriptorSet = 0;

    private readonly ImmutableArray<ParameterSlot> _slots;

    public KernelAbi Abi { get; }
    public int ScalarCount { get; }
    public PackedParameters? PackedParameters { get; }

    private KernelAbiLayout(
        KernelAbi abi,
        ImmutableArray<ParameterSlot> slots,
        int scalarCount,
        PackedParameters? packedParameters)
    {
        Abi = abi;
        _slots = slots;
        ScalarCount = scalarCount;
        PackedParameters = packedParameters;
    }

    public static KernelAbiLayout Create(IReadOnlyList<KernelParameter> parameters, KernelAbi abi)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        if (!Enum.IsDefined(abi)) throw new ArgumentOutOfRangeException(nameof(abi));
        var slots = ImmutableArray.CreateBuilder<ParameterSlot>(parameters.Count);
        var binding = 0;
        var scalar = 0;
        foreach (var parameter in parameters) {
            slots.Add(parameter.Kind == KernelParameterKind.PushConstant
                ? new(Scalar: new ScalarSlot(scalar++))
                : parameter.IsResource ? new(Binding: binding++) : default);
        }

        PackedParameters? packed = abi == KernelAbi.WebGpu && scalar != 0
            ? new(binding, (int)(((long)scalar + ScalarSlot.VectorWidth - 1) / ScalarSlot.VectorWidth))
            : null;
        return new(abi, slots.MoveToImmutable(), scalar, packed);
    }

    public IEnumerable<(KernelParameter Parameter, ParameterSlot Slot)> GetParameters(ShaderKernel kernel)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        if (kernel.Parameters.Count != _slots.Length)
            throw new ArgumentException("Kernel parameter count does not match the ABI layout.", nameof(kernel));
        return kernel.Parameters.Zip(_slots);
    }
}

public readonly record struct ParameterSlot(int? Binding = null, ScalarSlot? Scalar = null);

public readonly record struct ScalarSlot(int Index)
{
    public const int Size = 4;
    public const int VectorWidth = 4;
    public const int VectorSize = VectorWidth * Size;

    public int ByteOffset => Index * Size;
    public int VectorIndex => Index / VectorWidth;
    public int Lane => Index % VectorWidth;
}

public readonly record struct PackedParameters(int Binding, int VectorCount)
{
    public const string Name = "sia.parameters";

    public ulong ByteSize => (ulong)VectorCount * ScalarSlot.VectorSize;
}
