using System.Collections.Immutable;
using Sia.Shader.Compiler.Model;

namespace Sia.Shader.Compiler.Legalization;

public sealed class KernelAbiLayout
{
    public const int DescriptorSet = 0;

    private readonly ImmutableArray<ParameterSlot> _slots;

    public KernelAbi Abi { get; }
    internal ImmutableArray<ComputeScalarParameter> Scalars { get; }
    public int ScalarCount => Scalars.Length;
    public PackedParameters? PackedParameters { get; }

    private KernelAbiLayout(
        KernelAbi abi,
        ImmutableArray<ParameterSlot> slots,
        ImmutableArray<ComputeScalarParameter> scalars,
        PackedParameters? packedParameters)
    {
        Abi = abi;
        _slots = slots;
        Scalars = scalars;
        PackedParameters = packedParameters;
    }

    public static KernelAbiLayout Create(IReadOnlyList<KernelParameter> parameters, KernelAbi abi)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        if (!Enum.IsDefined(abi)) throw new ArgumentOutOfRangeException(nameof(abi));
        var slots = ImmutableArray.CreateBuilder<ParameterSlot>(parameters.Count);
        var binding = 0;
        var scalars = ImmutableArray.CreateBuilder<ComputeScalarParameter>();
        foreach (var parameter in parameters) {
            if (parameter.Kind == KernelParameterKind.PushConstant) {
                slots.Add(new(Scalar: new ScalarSlot(scalars.Count)));
                AddConstant(parameter.Name, parameter.ScalarType, parameter.PhysicalLayout?.LogicalType);
            }
            else slots.Add(parameter.IsResource ? new(Binding: binding++) : default);
        }

        PackedParameters? packed = abi == KernelAbi.WebGpu && scalars.Count != 0
            ? new(binding, (int)(((long)scalars.Count + ScalarSlot.VectorWidth - 1) / ScalarSlot.VectorWidth))
            : null;
        return new(abi, slots.MoveToImmutable(), scalars.ToImmutable(), packed);

        // The scalar block packs lanes consecutively, independent of storage-buffer padding.
        void AddConstant(string name, ShaderScalarType type, ShaderStructType? structure)
        {
            if (structure != null) {
                foreach (var field in structure.Fields)
                    AddConstant(name + "." + field.Name, field.Type, field.Structure);
                return;
            }
            var scalar = type switch {
                ShaderScalarType.Int32x2 or ShaderScalarType.Int32x3 or ShaderScalarType.Int32x4 => ShaderScalarType.Int32,
                ShaderScalarType.UInt32x2 or ShaderScalarType.UInt32x3 or ShaderScalarType.UInt32x4 => ShaderScalarType.UInt32,
                ShaderScalarType.Float32x2 or ShaderScalarType.Float32x3 or ShaderScalarType.Float32x4 => ShaderScalarType.Float32,
                _ => type
            };
            if (type == scalar) scalars.Add(new(name, type, scalars.Count * ScalarSlot.Size));
            else {
                var lanes = ShaderTypeLayout.GetSize(type) / ScalarSlot.Size;
                for (var i = 0; i < lanes; ++i)
                    scalars.Add(new(name + "." + "XYZW"[i], scalar, scalars.Count * ScalarSlot.Size));
            }
        }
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
