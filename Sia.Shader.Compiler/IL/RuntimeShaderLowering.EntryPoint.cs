using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using Sia.Shader.Compiler.Legalization;
using Sia.Shader.Compiler.Metadata;
using Sia.Shader.Compiler.Model;
using Sia.Shader.Compiler.Translation.IR;

namespace Sia.Shader.Compiler.IL;

internal sealed partial class RuntimeShaderLowering
{
    private void LowerEntryPoint(ShaderKernel kernel, KernelAbiLayout layout)
    {
        _entry = new ShaderFunction(kernel.Name) {
            Stage = kernel.Stage,
            WorkgroupSize = [
                Expression.U32(kernel.WorkgroupSize.X),
                Expression.U32(kernel.WorkgroupSize.Y),
                Expression.U32(kernel.WorkgroupSize.Z)
            ]
        };
        _module.Functions.Add(_entry);
        if (kernel.ReturnLayout is { } result) {
            _entry.ReturnType = IoType(result);
        }

        var arguments = BindEntryParameters(kernel, layout);
        Function(_entry, kernel.MetadataToken, arguments, kernel.ControlFlowGraph);
        BindOutputIntrinsics();
    }

    // Cache parameter positions, not bindings: two calls to the same helper
    // may use different counters or pass the same buffer more than once.
    private HashSet<int>? AtomicParameters(ShaderKernel kernel)
    {
        var cache = new Dictionary<int, HashSet<int>?>();
        return Visit(kernel.MetadataToken, kernel.ControlFlowGraph);

        HashSet<int>? Visit(int token, CilControlFlowGraph? graph = null)
        {
            if (cache.TryGetValue(token, out var cached)) return cached;
            cache[token] = null; // Cycles and unknown origins require conservative binding.
            var handle = (MethodDefinitionHandle)MetadataTokens.EntityHandle(token);
            if (graph is null) {
                var method = metadata.GetMethodDefinition(handle);
                if (method.RelativeVirtualAddress == 0 ||
                    pe.GetMethodBody(method.RelativeVirtualAddress).GetILBytes() is not { } bytes) return null;
                graph = CilControlFlowGraph.Decode(bytes);
            }
            var view = new ShaderCilView(graph, calls);
            var stack = new CilStackAnalyzer(metadata, handle);
            var parameters = new HashSet<int>();
            foreach (var block in view.ReachableBlocks) {
                for (var index = 0; index < block.Instructions.Count; index++) {
                    if (block.Instructions[index].OpCode.Name is not ("call" or "callvirt" or "newobj")) continue;
                    var call = view.ResolveCall(block, index);
                    if (call.Intrinsic is IntrinsicKind.AtomicAdd or IntrinsicKind.AtomicExchange) {
                        if (stack.ArgumentSource(view, block, index, call.ParameterCount) is not int receiver) return null;
                        parameters.Add(receiver);
                    }
                    else if (call.Intrinsic is null && MetadataTokens.EntityHandle(call.MetadataToken).Kind == HandleKind.MethodDefinition
                        && call.Signature.ParameterTypes.Any(static p => p.Name is MetadataNames.k_StorageBufferName or MetadataNames.k_WorkgroupMemoryName)) {
                        if (Visit(call.MetadataToken) is not { } used) return null;
                        foreach (var position in used) {
                            var depth = call.ParameterCount + (call.IsInstance ? 1 : 0) - 1 - position;
                            if (stack.ArgumentSource(view, block, index, depth) is not int source) return null;
                            parameters.Add(source);
                        }
                    }
                }
            }
            return cache[token] = parameters;
        }
    }

    private Value[] BindEntryParameters(ShaderKernel kernel, KernelAbiLayout layout)
    {
        var (parameters, packedType) = DeclarePushConstants(layout);
        var atomics = AtomicParameters(kernel);

        var arguments = new Value[kernel.Parameters.Count];
        foreach (var (parameter, slot) in layout.GetParameters(kernel)) {
            var name = $"sia_resource_{parameter.Position}";
            if (parameter.StageIoLayout is { } input) {
                var type = IoType(input);
                _entry.Arguments.Add(new(name, type));
                arguments[parameter.Position] = new(new Expression.Reference(name, type));
                continue;
            }

            switch (parameter.Kind) {
                case KernelParameterKind.SampledTexture2D:
                case KernelParameterKind.SampledTexture2DArray:
                case KernelParameterKind.Sampler:
                    var handle = HandleType(parameter.Kind);
                    _module.Globals.Add(new(name, handle, AddressSpace.Handle, StorageAccess.Read,
                        new(KernelAbiLayout.DescriptorSet, (uint)slot.Binding!.Value)));
                    arguments[parameter.Position] = new(new Expression.Reference(name, handle));
                    break;
                case KernelParameterKind.PushConstant:
                    var element = ParameterElementType(parameter);
                    var index = slot.Scalar!.Value.Index;
                    arguments[parameter.Position] = new(LoadPushConstant(parameters!, packedType, ref index, element));
                    break;
                default:
                    arguments[parameter.Position] = BindBuffer(kernel, parameter, name, atomics?.Contains(parameter.Position) ?? true, slot.Binding);
                    break;
            }
        }
        return arguments;
    }

    private (Expression.Reference? Reference, ShaderType.Array? PackedType) DeclarePushConstants(
        KernelAbiLayout layout)
    {
        if (layout.ScalarCount == 0) {
            return (null, null);
        }

        var packed = layout.PackedParameters;
        var packedType = packed is { } block
            ? new ShaderType.Array(new ShaderType.Vector(ScalarSlot.VectorWidth, ShaderType.U32), (uint)block.VectorCount)
            : null;
        var members = packedType is null
            ? layout.Scalars.Select(static (scalar, i) =>
                new StructMember($"p{i}", Type(scalar.Type), (uint)scalar.ByteOffset)).ToArray()
            : [new StructMember("data", packedType)];
        var type = new ShaderType.Structure("SiaParameters", members);
        _module.Structures.Add(type);

        var space = packedType is null ? AddressSpace.Immediate : AddressSpace.Uniform;
        const string name = "sia_parameters";
        _module.Globals.Add(new(name, type, space, StorageAccess.Read,
            packed is { } binding ? new(KernelAbiLayout.DescriptorSet, (uint)binding.Binding) : null));
        return (new(name, new ShaderType.Pointer(type, space, StorageAccess.Read)), packedType);
    }

    private static Expression LoadPushConstant(
        Expression parameters,
        ShaderType.Array? packedType,
        ref int index,
        ShaderType element)
    {
        if (element is ShaderType.Structure structure) {
            var values = new Expression[structure.Members.Count];
            for (var i = 0; i < values.Length; i++)
                values[i] = LoadPushConstant(parameters, packedType, ref index, structure.Members[i].Type);
            return new Expression.Construct(element, values);
        }
        if (element is ShaderType.Vector shape) {
            var lanes = new Expression[shape.Size];
            for (var i = 0; i < lanes.Length; i++)
                lanes[i] = LoadPushConstant(parameters, packedType, ref index, shape.Component);
            return new Expression.Construct(element, lanes);
        }
        var slot = new ScalarSlot(index++);
        if (packedType is null) {
            return new Expression.Load(new Expression.Member(parameters, $"p{slot.Index}", Pointer(parameters, element)));
        }

        var array = new Expression.Member(parameters, "data", Pointer(parameters, packedType));
        var vector = new Expression.Access(array, Expression.U32((uint)slot.VectorIndex), Pointer(array, packedType.Element));
        var value = new Expression.Load(new Expression.Access(
            vector, Expression.U32((uint)slot.Lane), Pointer(vector, ShaderType.U32)));
        return element == ShaderType.Bool
            ? new Expression.Binary("!=", value, Expression.U32(0), ShaderType.Bool)
            : Convert(value, element, bitcast: true);
    }

    private Value BindBuffer(
        ShaderKernel kernel,
        KernelParameter parameter,
        string name,
        bool usesAtomics,
        int? binding)
    {
        var element = ParameterElementType(parameter);
        var space = parameter.Kind switch {
            KernelParameterKind.WorkgroupMemory => AddressSpace.Workgroup,
            KernelParameterKind.UniformBuffer => AddressSpace.Uniform,
            KernelParameterKind.StorageBuffer or KernelParameterKind.ReadOnlyStorageBuffer => AddressSpace.Storage,
            _ => throw Error(0, $"Runtime resource kind {parameter.Kind} is not supported.")
        };
        var readOnly = parameter.Kind is KernelParameterKind.ReadOnlyStorageBuffer or KernelParameterKind.UniformBuffer;
        var access = readOnly ? StorageAccess.Read : StorageAccess.ReadWrite;
        if (usesAtomics && !readOnly && element is ShaderType.Scalar { Kind: ScalarKind.Sint or ScalarKind.Uint } integer) {
            element = new ShaderType.Atomic(integer);
        }

        var count = space == AddressSpace.Workgroup
            ? checked(kernel.WorkgroupSize.X * kernel.WorkgroupSize.Y * kernel.WorkgroupSize.Z)
            : (uint?)parameter.BufferLength;
        var array = new ShaderType.Array(element, count,
            parameter.PhysicalLayout is { } layout ? (uint)layout.ArrayStride : null);
        if (space == AddressSpace.Workgroup) {
            _module.Globals.Add(new(name, array, space, access));
            return new(new Expression.Reference(name, new ShaderType.Pointer(array, space, access)), Place: true);
        }

        var wrapper = new ShaderType.Structure($"SiaResource{parameter.Position}", [new("data", array)]);
        _module.Structures.Add(wrapper);
        _module.Globals.Add(new(name, wrapper, space, access, new(KernelAbiLayout.DescriptorSet, (uint)binding!.Value)));
        var reference = new Expression.Reference(name, new ShaderType.Pointer(wrapper, space, access));
        return new(new Expression.Member(reference, "data", Pointer(reference, array)), Place: true);
    }

    private void BindOutputIntrinsics()
    {
        if (_outputs.Count == 0) return;
        if (_entry.ReturnType is not ShaderType.Void) {
            throw Error(0, "Explicit stage results cannot be combined with GPU output intrinsics.");
        }

        var members = new StructMember[_outputs.Count];
        var values = new Expression[_outputs.Count];
        var index = 0;
        foreach (var ((location, flat), target) in _outputs) {
            var name = location.HasValue ? $"output{location}" : "position";
            members[index] = new(name, ValueType(target), Binding: IntrinsicBinding(location, flat));
            values[index++] = new Expression.Load(target);
        }
        var type = new ShaderType.Structure("SiaOutput", members);
        _module.Structures.Add(type);
        _entry.ReturnType = type;
        _entryResult = new Expression.Construct(type, values);
    }

    private static ShaderType HandleType(KernelParameterKind kind)
        => kind switch {
            KernelParameterKind.Sampler => new ShaderType.Sampler(),
            KernelParameterKind.SampledTexture2DArray => new ShaderType.Image(ImageDimension.D2, ShaderType.F32, Arrayed: true),
            _ => new ShaderType.Image(ImageDimension.D2, ShaderType.F32)
        };

    private ShaderType ParameterElementType(KernelParameter parameter)
        => parameter.PhysicalLayout is { } layout ? PhysicalType(layout) : Type(parameter.ScalarType);

    private ShaderType.Structure PhysicalType(PhysicalStructLayout layout)
    {
        if (_structures.TryGetValue(layout.LogicalType.Name, out var existing)) {
            return existing;
        }
        var fields = layout.LogicalType.Fields.Select((field, index) => {
            var physical = layout.GetLogicalMember(index);
            var type = physical.Structure is { } child ? PhysicalType(child) : Type(field.Type);
            return new StructMember(field.Name, type, (uint)physical.Offset);
        }).ToArray();
        var type = new ShaderType.Structure(Name("structure"), fields);
        _structures.Add(layout.LogicalType.Name, type);
        _module.Structures.Add(type);
        return type;
    }

    private ShaderType.Structure IoType(StageIoLayout layout)
    {
        if (_structures.TryGetValue(layout.Name, out var existing)) {
            return existing;
        }
        var fields = layout.Fields.Select(StageIoMember).ToArray();
        var type = new ShaderType.Structure(Name("io"), fields);
        _structures.Add(layout.Name, type);
        _module.Structures.Add(type);
        return type;
    }

    private static StructMember StageIoMember(StageIoField field)
        => new(field.Name, Type(field.Type), Binding: StageIoBinding(
            field.Kind, field.Location, field.Interpolation, field.Sampling));

    private static IoBinding IntrinsicBinding(uint? location, bool flat)
        => StageIoBinding(location.HasValue ? StageIoKind.Location : StageIoKind.Position,
            location, flat ? InterpolationMode.Flat : null, null);

    private static IoBinding StageIoBinding(
        StageIoKind kind,
        uint? location,
        InterpolationMode? interpolation,
        InterpolationSampling? sampling)
        => new(
            location,
            kind switch {
                StageIoKind.Position or StageIoKind.FragmentPosition => "position",
                StageIoKind.VertexIndex => "vertex_index",
                StageIoKind.InstanceIndex => "instance_index",
                StageIoKind.FrontFacing => "front_facing",
                StageIoKind.FragmentDepth => "frag_depth",
                _ => null
            },
            interpolation switch {
                InterpolationMode.Flat => "flat",
                InterpolationMode.Linear => "linear",
                InterpolationMode.Perspective => "perspective",
                _ => null
            },
            interpolation == InterpolationMode.Flat ? null : sampling switch {
                InterpolationSampling.Centroid => "centroid",
                InterpolationSampling.Center => "center",
                _ => null
            });
}
