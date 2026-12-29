using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.Intrinsics;
using Sia.Shader.Compiler.Analysis;
using Sia.Shader.Compiler.Diagnostics;
using Sia.Shader.Compiler.IL;
using Sia.Shader.Compiler.Legalization;
using Sia.Shader.Compiler.Metadata;
using Sia.Shader.Compiler.Model;

namespace Sia.Shader.Compiler;

public sealed class CilFrontend
{
    public CilFrontendResult Analyze(string assemblyPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assemblyPath);

        using var stream = File.OpenRead(assemblyPath);
        using var peReader = new PEReader(stream, PEStreamOptions.PrefetchEntireImage);
        using var intrinsics = IntrinsicCatalog.Open(assemblyPath);
        return Analyze(peReader, intrinsics, assemblyPath);
    }

    public CilFrontendResult Analyze(ReadOnlyMemory<byte> assemblyImage, ReadOnlyMemory<byte> intrinsicImage = default)
    {
        if (assemblyImage.IsEmpty) throw new ArgumentException("Shader assembly image is empty.", nameof(assemblyImage));
        using var stream = new MemoryStream(assemblyImage.ToArray(), writable: false);
        using var peReader = new PEReader(stream, PEStreamOptions.PrefetchEntireImage);
        using var intrinsics = IntrinsicCatalog.Open(intrinsicImage);
        return Analyze(peReader, intrinsics, "<memory>");
    }

    public static CilFrontendResult Analyze(PEReader peReader, IntrinsicCatalog intrinsics, string assemblyPath)
    {
        ArgumentNullException.ThrowIfNull(peReader);
        ArgumentNullException.ThrowIfNull(intrinsics);
        ArgumentException.ThrowIfNullOrWhiteSpace(assemblyPath);
        if (!peReader.HasMetadata) {
            throw new BadImageFormatException(
                $"'{assemblyPath}' does not contain managed metadata.");
        }

        var reader = peReader.GetMetadataReader();
        var resolver = new CilCallResolver(reader, intrinsics);
        var kernels = new List<ShaderKernel>();
        var diagnostics = new List<CompilationDiagnostic>();
        foreach (var typeHandle in reader.TypeDefinitions) {
            var type = reader.GetTypeDefinition(typeHandle);
            var declaringType = MetadataNames.GetTypeName(reader, typeHandle);
            foreach (var methodHandle in type.GetMethods()) {
                var method = reader.GetMethodDefinition(methodHandle);
                if (!TryGetShaderDeclaration(
                    reader,
                    method,
                    out var stage,
                    out var workgroupSize,
                    out var hasStateMachine)) {
                    continue;
                }

                var methodName = reader.GetString(method.Name);
                var qualifiedName = $"{declaringType}.{methodName}";
                if (!ValidateKernelDeclaration(
                    reader,
                    method,
                    qualifiedName,
                    stage,
                    workgroupSize,
                    hasStateMachine,
                    diagnostics)) {
                    continue;
                }

                try {
                    var body = peReader.GetMethodBody(method.RelativeVirtualAddress);
                    var il = body.GetILBytes() ?? throw new InvalidDataException(
                        "The kernel method body does not contain CIL bytes.");
                    var view = ShaderCilView.Decode(reader, methodHandle, il, resolver);

                    if (body.ExceptionRegions.Length != 0) {
                        diagnostics.Add(new CompilationDiagnostic(
                            CompilationDiagnosticIds.ExceptionHandling,
                            CompilationDiagnosticSeverity.Error,
                            "Exception regions are not supported inside a shader.",
                            qualifiedName));
                    }

                    IReadOnlyList<KernelParameter> parameters;
                    StageIoLayout? returnLayout;
                    try {
                        parameters = DecodeParameters(reader, method, stage);
                        returnLayout = stage == ShaderStage.Compute ? null : DecodeReturnLayout(reader, method, stage);
                    }
                    catch (InvalidDataException exception) {
                        diagnostics.Add(new(CompilationDiagnosticIds.InvalidKernelSignature,
                            CompilationDiagnosticSeverity.Error, exception.Message, qualifiedName));
                        continue;
                    }
                    ShaderLegalityAnalyzer.Analyze(
                        qualifiedName,
                        view,
                        diagnostics,
                        returnLayout?.Name);
                    kernels.Add(new ShaderKernel(
                        declaringType,
                        methodName,
                        MetadataTokens.GetToken(methodHandle),
                        stage,
                        workgroupSize,
                        parameters,
                        returnLayout,
                        view.Graph));
                }
                catch (InvalidDataException exception) {
                    diagnostics.Add(new CompilationDiagnostic(
                        CompilationDiagnosticIds.InvalidControlFlow,
                        CompilationDiagnosticSeverity.Error,
                        exception.Message,
                        qualifiedName));
                }
            }
        }

        return new CilFrontendResult(kernels, diagnostics);
    }

    private static bool TryGetShaderDeclaration(
        MetadataReader reader,
        MethodDefinition method,
        out ShaderStage stage,
        out WorkgroupSize workgroupSize,
        out bool hasStateMachine)
    {
        ShaderStage? declaredStage = null;
        hasStateMachine = false;
        workgroupSize = new WorkgroupSize(1, 1, 1);
        foreach (var attributeHandle in method.GetCustomAttributes()) {
            var attribute = reader.GetCustomAttribute(attributeHandle);
            var attributeName = MetadataNames.GetAttributeTypeName(reader, attribute);
            if (attributeName == "System.Runtime.CompilerServices.AsyncStateMachineAttribute") {
                hasStateMachine = true;
                continue;
            }
            ShaderStage currentStage;
            if (attributeName == MetadataNames.k_ComputeShaderAttributeName) {
                currentStage = ShaderStage.Compute;
                var value = attribute.DecodeValue(new CustomAttributeTypeProvider());
                if (value.FixedArguments.Length != 3) {
                    throw new BadImageFormatException(
                        "ComputeShaderAttribute must contain three fixed arguments.");
                }
                workgroupSize = new WorkgroupSize(
                    Convert.ToUInt32(value.FixedArguments[0].Value),
                    Convert.ToUInt32(value.FixedArguments[1].Value),
                    Convert.ToUInt32(value.FixedArguments[2].Value));
            }
            else if (attributeName == MetadataNames.k_VertexShaderAttributeName) {
                currentStage = ShaderStage.Vertex;
            }
            else if (attributeName == MetadataNames.k_FragmentShaderAttributeName) {
                currentStage = ShaderStage.Fragment;
            }
            else {
                continue;
            }

            if (declaredStage != null) {
                throw new BadImageFormatException(
                    "A shader method must declare exactly one shader stage attribute.");
            }
            declaredStage = currentStage;
        }

        stage = declaredStage.GetValueOrDefault();
        return declaredStage != null;
    }

    private static bool ValidateKernelDeclaration(
        MetadataReader reader,
        MethodDefinition method,
        string qualifiedName,
        ShaderStage stage,
        WorkgroupSize workgroupSize,
        bool hasStateMachine,
        ICollection<CompilationDiagnostic> diagnostics)
    {
        var valid = true;
        var runtimeAsync = (method.ImplAttributes & MethodImplAttributes.Async) != 0;
        var validReturn = runtimeAsync
            ? stage == ShaderStage.Compute && method.DecodeSignature(new KernelTypeProvider(), null).ReturnType is {
                Name: "System.Threading.Tasks.Task" or "System.Threading.Tasks.ValueTask", IsByReference: false
            }
            : stage != ShaderStage.Compute || method.DecodeSignature(SignatureTypeProvider.Instance, null).ReturnType.IsVoid;
        if (hasStateMachine || (method.Attributes & MethodAttributes.Static) == 0 || !validReturn) {
            diagnostics.Add(new CompilationDiagnostic(
                CompilationDiagnosticIds.InvalidKernelSignature,
                CompilationDiagnosticSeverity.Error,
                stage switch {
                    ShaderStage.Compute when hasStateMachine =>
                        "Async state machines are unsupported. Use async Task or ValueTask with runtime-async=on.",
                    ShaderStage.Compute => "A compute shader must be static and return void or use runtime async with Task or ValueTask.",
                    _ => "A raster shader must be a synchronous static method."
                },
                qualifiedName));
            valid = false;
        }

        if (method.RelativeVirtualAddress == 0) {
            diagnostics.Add(new CompilationDiagnostic(
                CompilationDiagnosticIds.InvalidKernelSignature,
                CompilationDiagnosticSeverity.Error,
                "A shader must have a CIL method body.",
                qualifiedName));
            valid = false;
        }

        if (stage == ShaderStage.Compute &&
            (workgroupSize.X == 0 || workgroupSize.Y == 0 || workgroupSize.Z == 0)) {
            diagnostics.Add(new CompilationDiagnostic(
                CompilationDiagnosticIds.InvalidWorkgroupSize,
                CompilationDiagnosticSeverity.Error,
                "Compute workgroup dimensions must be greater than zero.",
                qualifiedName));
            valid = false;
        }

        return valid;
    }

    private static IReadOnlyList<KernelParameter> DecodeParameters(
        MetadataReader reader,
        MethodDefinition method,
        ShaderStage stage)
    {
        var signature = method.DecodeSignature(new KernelTypeProvider(), genericContext: null);
        var parameterDefinitions = method.GetParameters()
            .Select(reader.GetParameter)
            .Where(static parameter => parameter.SequenceNumber != 0)
            .OrderBy(static parameter => parameter.SequenceNumber)
            .ToArray();
        var parameters = new KernelParameter[signature.ParameterTypes.Length];
        for (var position = 0; position < signature.ParameterTypes.Length; position++) {
            var type = signature.ParameterTypes[position];
            var (kind, scalarType, physicalLayout, stageIoLayout) =
                DecodeParameterType(reader, type, stage);
            var definition = parameterDefinitions[position];
            var bufferLength = DecodeBufferLength(reader, definition);
            if (bufferLength != null &&
                kind != KernelParameterKind.ReadOnlyStorageBuffer) {
                throw new InvalidDataException(
                    $"BufferLengthAttribute can only annotate a read-only storage buffer, " +
                    $"not '{reader.GetString(definition.Name)}'.");
            }
            var valueType = type.ElementType ?? type;
            parameters[position] = new KernelParameter(
                reader.GetString(definition.Name),
                position,
                kind,
                scalarType,
                physicalLayout,
                stageIoLayout,
                bufferLength) {
                EnumType = ValueTypes.TryEnum(reader, valueType, out _) ? valueType.Key : null
            };
        }
        if (parameters.Count(static parameter =>
            parameter.Kind == KernelParameterKind.StageInput) > 1) {
            throw new InvalidDataException("A raster shader can declare only one stage-input parameter.");
        }
        return parameters;
    }

    private static int? DecodeBufferLength(
        MetadataReader reader,
        Parameter definition)
    {
        int? length = null;
        foreach (var attributeHandle in definition.GetCustomAttributes()) {
            var attribute = reader.GetCustomAttribute(attributeHandle);
            if (MetadataNames.GetAttributeTypeName(reader, attribute) !=
                MetadataNames.k_BufferLengthAttributeName) {
                continue;
            }
            if (length != null) {
                throw new InvalidDataException(
                    "A shader parameter cannot declare multiple BufferLength attributes.");
            }
            var value = attribute.DecodeValue(new CustomAttributeTypeProvider());
            length = Convert.ToInt32(value.FixedArguments.Single().Value);
            if (length <= 0) {
                throw new InvalidDataException("A shader buffer length must be greater than zero.");
            }
        }
        return length;
    }

    private static (
        KernelParameterKind Kind,
        ShaderScalarType ScalarType,
        PhysicalStructLayout? PhysicalLayout,
        StageIoLayout? StageIoLayout)
        DecodeParameterType(MetadataReader reader, KernelType type, ShaderStage stage)
    {
        if (TryDecodeStageIoLayout(reader, type, stage, true, out var stageIoLayout)) {
            return (
                KernelParameterKind.StageInput,
                ShaderScalarType.Struct,
                null,
                stageIoLayout);
        }
        if (type.Name == MetadataNames.k_Texture2DName) {
            return (KernelParameterKind.SampledTexture2D, ShaderScalarType.Float32, null, null);
        }
        if (type.Name == MetadataNames.k_Texture2DArrayName) {
            return (KernelParameterKind.SampledTexture2DArray, ShaderScalarType.Float32, null, null);
        }
        if (type.Name == MetadataNames.k_SamplerName) {
            return (KernelParameterKind.Sampler, ShaderScalarType.Float32, null, null);
        }
        if (type.Name == MetadataNames.k_ReadOnlyStorageBufferName && type.ElementType != null) {
            var (elementType, layout) = DecodeBufferElementType(reader, type.ElementType, storageElement: true);
            return (KernelParameterKind.ReadOnlyStorageBuffer, elementType, layout, null);
        }
        if (type.Name == MetadataNames.k_StorageBufferName && type.ElementType != null) {
            var (elementType, layout) = DecodeBufferElementType(reader, type.ElementType, storageElement: true);
            return (KernelParameterKind.StorageBuffer, elementType, layout, null);
        }
        if (type.Name == MetadataNames.k_WorkgroupMemoryName && type.ElementType != null) {
            return (
                KernelParameterKind.WorkgroupMemory,
                DecodeScalarType(reader, type.ElementType),
                null,
                null);
        }
        if (ValueTypes.TryStruct(reader, type, out _)) {
            var (elementType, layout) = DecodeBufferElementType(reader, type, storageElement: false);
            return (KernelParameterKind.PushConstant, elementType, layout, null);
        }
        return (KernelParameterKind.PushConstant, DecodePushConstantType(reader, type), null, null);
    }

    private static StageIoLayout? DecodeReturnLayout(
        MetadataReader reader,
        MethodDefinition method,
        ShaderStage stage)
    {
        var returnType = method.DecodeSignature(new KernelTypeProvider(), genericContext: null).ReturnType;
        if (returnType.Name == "System.Void") {
            return null;
        }
        if (!TryDecodeStageIoLayout(reader, returnType, stage, false, out var layout)) {
            throw new InvalidDataException(
                $"Raster-shader return type '{returnType.Name}' does not declare stage-output semantics.");
        }
        return layout;
    }

    private static bool TryDecodeStageIoLayout(
        MetadataReader reader,
        KernelType type,
        ShaderStage stage,
        bool input,
        out StageIoLayout? layout)
    {
        layout = null;
        var typeName = type.Key;
        var typeHandle = type.Definition;
        if (typeHandle.IsNil) {
            return false;
        }

        var definition = reader.GetTypeDefinition(typeHandle);
        var fields = new List<StageIoField>();
        var unannotatedFields = new List<string>();
        var hasSemantic = false;
        foreach (var fieldHandle in definition.GetFields()) {
            var field = reader.GetFieldDefinition(fieldHandle);
            if ((field.Attributes & FieldAttributes.Static) != 0) {
                continue;
            }

            StageIoKind? kind = null;
            uint? location = null;
            InterpolationMode? interpolation = null;
            InterpolationSampling? sampling = null;
            foreach (var attributeHandle in field.GetCustomAttributes()) {
                var attribute = reader.GetCustomAttribute(attributeHandle);
                var attributeName = MetadataNames.GetAttributeTypeName(reader, attribute);
                var currentKind = attributeName switch {
                    MetadataNames.k_LocationAttributeName => StageIoKind.Location,
                    MetadataNames.k_PositionAttributeName => StageIoKind.Position,
                    MetadataNames.k_VertexIndexAttributeName => StageIoKind.VertexIndex,
                    MetadataNames.k_InstanceIndexAttributeName => StageIoKind.InstanceIndex,
                    MetadataNames.k_FragmentPositionAttributeName => StageIoKind.FragmentPosition,
                    MetadataNames.k_FrontFacingAttributeName => StageIoKind.FrontFacing,
                    MetadataNames.k_FragmentDepthAttributeName => StageIoKind.FragmentDepth,
                    _ => (StageIoKind?)null
                };
                if (currentKind != null) {
                    if (kind != null) {
                        throw new InvalidDataException(
                            $"Stage-I/O field '{typeName}.{reader.GetString(field.Name)}' has multiple semantics.");
                    }
                    kind = currentKind;
                    hasSemantic = true;
                    if (currentKind == StageIoKind.Location) {
                        var value = attribute.DecodeValue(new CustomAttributeTypeProvider());
                        location = Convert.ToUInt32(value.FixedArguments[0].Value);
                    }
                }
                else if (attributeName == MetadataNames.k_FlatAttributeName) {
                    if (interpolation != null) {
                        throw new InvalidDataException(
                            $"Stage-I/O field '{typeName}.{reader.GetString(field.Name)}' has multiple interpolation attributes.");
                    }
                    interpolation = InterpolationMode.Flat;
                    sampling = InterpolationSampling.Center;
                }
                else if (attributeName == MetadataNames.k_InterpolateAttributeName) {
                    if (interpolation != null) {
                        throw new InvalidDataException(
                            $"Stage-I/O field '{typeName}.{reader.GetString(field.Name)}' has multiple interpolation attributes.");
                    }
                    var value = attribute.DecodeValue(new CustomAttributeTypeProvider());
                    interpolation = (InterpolationMode)Convert.ToInt32(value.FixedArguments[0].Value);
                    sampling = (InterpolationSampling)Convert.ToInt32(value.FixedArguments[1].Value);
                    if (!Enum.IsDefined(interpolation.Value) || !Enum.IsDefined(sampling.Value)) {
                        throw new InvalidDataException(
                            $"Stage-I/O field '{typeName}.{reader.GetString(field.Name)}' has invalid interpolation values.");
                    }
                }
            }

            if (kind == null) {
                if (interpolation != null) {
                    throw new InvalidDataException(
                        $"Stage-I/O field '{typeName}.{reader.GetString(field.Name)}' uses interpolation without Location.");
                }
                unannotatedFields.Add(reader.GetString(field.Name));
                continue;
            }

            var fieldType = field.DecodeSignature(new KernelTypeProvider(), type.Arguments);
            if (!TryDecodeScalarType(reader, fieldType, out var scalarType)) {
                throw new InvalidDataException(
                    $"Stage-I/O field '{typeName}.{reader.GetString(field.Name)}' has unsupported type '{fieldType.Name}'.");
            }
            if (kind == StageIoKind.Location &&
                interpolation == null &&
                IsIntegerType(scalarType) &&
                (stage == ShaderStage.Vertex && !input ||
                 stage == ShaderStage.Fragment && input)) {
                interpolation = InterpolationMode.Flat;
                sampling = InterpolationSampling.Center;
            }
            ValidateStageIoField(typeName, reader.GetString(field.Name), stage, input,
                kind.Value, scalarType, interpolation, sampling);
            fields.Add(new StageIoField(
                ValueTypes.FieldName(reader.GetString(field.Name)),
                MetadataTokens.GetToken(fieldHandle),
                kind.Value,
                scalarType,
                location,
                interpolation,
                sampling) {
                EnumType = ValueTypes.TryEnum(reader, fieldType, out _) ? fieldType.Key : null
            });
        }

        if (!hasSemantic) {
            return false;
        }
        if (unannotatedFields.Count != 0) {
            throw new InvalidDataException(
                $"Every instance field in stage-I/O struct '{typeName}' must declare a semantic; " +
                $"missing: {string.Join(", ", unannotatedFields)}.");
        }
        if (fields.Count == 0) {
            throw new InvalidDataException($"Stage-I/O struct '{typeName}' has no semantic fields.");
        }
        var duplicateLocation = fields
            .Where(static field => field.Kind == StageIoKind.Location)
            .GroupBy(static field => field.Location)
            .FirstOrDefault(static group => group.Count() > 1);
        if (duplicateLocation != null) {
            throw new InvalidDataException(
                $"Stage-I/O struct '{typeName}' declares location {duplicateLocation.Key} more than once.");
        }
        var duplicateBuiltin = fields
            .Where(static field => field.Kind != StageIoKind.Location)
            .GroupBy(static field => field.Kind)
            .FirstOrDefault(static group => group.Count() > 1);
        if (duplicateBuiltin != null) {
            throw new InvalidDataException(
                $"Stage-I/O struct '{typeName}' declares {duplicateBuiltin.Key} more than once.");
        }
        if (!input && stage == ShaderStage.Vertex &&
            fields.All(static field => field.Kind != StageIoKind.Position)) {
            throw new InvalidDataException(
                $"Vertex output '{typeName}' must declare one Position field.");
        }
        layout = new StageIoLayout(typeName, fields);
        return true;
    }

    private static void ValidateStageIoField(
        string typeName,
        string fieldName,
        ShaderStage stage,
        bool input,
        StageIoKind kind,
        ShaderScalarType type,
        InterpolationMode? interpolation,
        InterpolationSampling? sampling)
    {
        var validSemantic = (stage, input, kind) switch {
            (ShaderStage.Vertex, true, StageIoKind.Location or
                StageIoKind.VertexIndex or StageIoKind.InstanceIndex) => true,
            (ShaderStage.Vertex, false, StageIoKind.Location or
                StageIoKind.Position) => true,
            (ShaderStage.Fragment, true, StageIoKind.Location or
                StageIoKind.FragmentPosition or StageIoKind.FrontFacing) => true,
            (ShaderStage.Fragment, false, StageIoKind.Location or
                StageIoKind.FragmentDepth) => true,
            _ => false
        };
        if (!validSemantic) {
            throw new InvalidDataException(
                $"Stage-I/O semantic {kind} is invalid on '{typeName}.{fieldName}'.");
        }
        var expectedType = kind switch {
            StageIoKind.Position or StageIoKind.FragmentPosition =>
                ShaderScalarType.Float32x4,
            StageIoKind.VertexIndex or StageIoKind.InstanceIndex =>
                ShaderScalarType.UInt32,
            StageIoKind.FrontFacing => ShaderScalarType.Boolean,
            StageIoKind.FragmentDepth => ShaderScalarType.Float32,
            _ => (ShaderScalarType?)null
        };
        if (expectedType != null && type != expectedType) {
            throw new InvalidDataException(
                $"Stage-I/O field '{typeName}.{fieldName}' must have type '{expectedType.Value}'.");
        }
        if (kind == StageIoKind.Location && !IsLocationType(type)) {
            throw new InvalidDataException(
                $"Stage-I/O location field '{typeName}.{fieldName}' has unsupported type '{type}'.");
        }
        if (interpolation != null && (kind != StageIoKind.Location ||
            stage == ShaderStage.Vertex && input ||
            stage == ShaderStage.Fragment && !input)) {
            throw new InvalidDataException(
                $"Interpolation is valid only on vertex-output and fragment-input Location fields, " +
                $"not '{typeName}.{fieldName}'.");
        }
        if (interpolation == InterpolationMode.Flat &&
            sampling != InterpolationSampling.Center) {
            throw new InvalidDataException(
                $"Flat interpolation on '{typeName}.{fieldName}' does not accept a sampling mode.");
        }
        if (kind == StageIoKind.Location && IsIntegerType(type) &&
            (stage == ShaderStage.Vertex && !input ||
             stage == ShaderStage.Fragment && input) &&
            interpolation != InterpolationMode.Flat) {
            throw new InvalidDataException(
                $"Integer stage-I/O field '{typeName}.{fieldName}' must use flat interpolation.");
        }
    }

    private static (ShaderScalarType Type, PhysicalStructLayout? Layout)
        DecodeBufferElementType(MetadataReader reader, KernelType type, bool storageElement)
    {
        if (TryDecodeScalarType(reader, type, out var scalarType)) {
            if (IsHostShareableType(scalarType)) {
                return (scalarType, null);
            }
            throw new InvalidDataException(
                $"Storage-buffer element type '{type.Name}' is not host-shareable.");
        }
        var logicalType = DecodeStructType(reader, type, [], storageElement);
        return (
            ShaderScalarType.Struct,
            new ShaderLayoutEngine().Legalize(logicalType, ShaderAddressSpace.Storage));
    }

    private static ShaderStructType DecodeStructType(
        MetadataReader reader, KernelType type, HashSet<string> path, bool storageElement = false)
    {
        if (!ValueTypes.TryStruct(reader, type, out var definition)) {
            throw new InvalidDataException(
                $"Shader struct '{type.Key}' must be a value type declared in the shader assembly.");
        }
        if (!path.Add(type.Key))
            throw new InvalidDataException($"Recursive shader struct '{type.Key}'.");
        var fields = new List<ShaderStructField>();
        List<(int Start, int End)>? ranges = null;
        foreach (var (name, fieldType, offset) in ValueTypes.Fields(reader, type, definition)) {
            var scalar = TryDecodeScalarType(reader, fieldType, out var scalarType);
            if (offset != null && (!storageElement || !scalar))
                throw new InvalidDataException($"Explicit layout requires a flat storage-buffer element, got '{type.Key}'.");
            if (!scalar) {
                fields.Add(new(name, ShaderScalarType.Struct) { Structure = DecodeStructType(reader, fieldType, path) });
                continue;
            }
            if (!IsHostShareableType(scalarType)) {
                throw new InvalidDataException(
                    $"Shader struct field '{type.Key}.{name}' " +
                    $"has unsupported type '{fieldType.Name}'.");
            }
            if (offset is int start) {
                // Sia.Math vectors occupy a full Vector128 on the host, even for two or three lanes.
                var size = scalarType is ShaderScalarType.Int32 or ShaderScalarType.UInt32 or ShaderScalarType.Float32
                    ? sizeof(uint) : Vector128<byte>.Count;
                if (start < 0 || start > int.MaxValue - size)
                    throw new InvalidDataException($"Invalid offset for '{type.Key}.{name}'.");
                ranges ??= [];
                foreach (var range in ranges) {
                    if (start < range.End && range.Start < start + size)
                        throw new InvalidDataException($"Overlapping explicit fields in '{type.Key}.{name}'.");
                }
                ranges.Add((start, start + size));
            }
            fields.Add(new(name, scalarType));
        }
        path.Remove(type.Key);
        return new ShaderStructType(type.Key, fields);
    }

    private static ShaderScalarType DecodePushConstantType(MetadataReader reader, KernelType type)
    {
        if (TryDecodeScalarType(reader, type, out var scalar) &&
            scalar is ShaderScalarType.Int32 or ShaderScalarType.UInt32 or ShaderScalarType.Float32)
            return scalar;
        throw new InvalidDataException(
            $"Push-constant type '{type.Name}' is not supported; use a storage buffer for vector data.");
    }

    private static ShaderScalarType DecodeScalarType(MetadataReader reader, KernelType type) =>
        TryDecodeScalarType(reader, type, out var scalarType)
            ? scalarType
            : throw new InvalidDataException($"Kernel parameter type '{type.Name}' is not supported.");

    private static bool TryDecodeScalarType(MetadataReader reader, KernelType type, out ShaderScalarType scalarType)
    {
        if (ValueTypes.TryEnum(reader, type, out var underlying)) {
            scalarType = underlying switch {
                "System.Int32" => ShaderScalarType.Int32,
                "System.UInt32" => ShaderScalarType.UInt32,
                _ => throw new InvalidDataException($"Shader ABI enum '{type.Name}' requires an int or uint underlying type.")
            };
            return true;
        }
        scalarType = type.Name switch {
            "System.Boolean" => ShaderScalarType.Boolean,
            "System.Int32" => ShaderScalarType.Int32,
            "System.UInt32" => ShaderScalarType.UInt32,
            "System.Single" => ShaderScalarType.Float32,
            "Sia.Math.int2" => ShaderScalarType.Int32x2,
            "Sia.Math.int3" => ShaderScalarType.Int32x3,
            "Sia.Math.int4" => ShaderScalarType.Int32x4,
            "Sia.Math.uint2" => ShaderScalarType.UInt32x2,
            "Sia.Math.uint3" => ShaderScalarType.UInt32x3,
            "Sia.Math.uint4" => ShaderScalarType.UInt32x4,
            "Sia.Math.float2" => ShaderScalarType.Float32x2,
            "Sia.Math.float3" => ShaderScalarType.Float32x3,
            "Sia.Math.float4" => ShaderScalarType.Float32x4,
            _ => ShaderScalarType.Struct
        };
        return scalarType != ShaderScalarType.Struct;
    }

    private static bool IsLocationType(ShaderScalarType type) =>
        type != ShaderScalarType.Boolean && type != ShaderScalarType.Struct;

    private static bool IsIntegerType(ShaderScalarType type) => type is
        ShaderScalarType.Int32 or ShaderScalarType.UInt32 or
        ShaderScalarType.Int32x2 or ShaderScalarType.Int32x3 or ShaderScalarType.Int32x4 or
        ShaderScalarType.UInt32x2 or ShaderScalarType.UInt32x3 or ShaderScalarType.UInt32x4;

    private static bool IsHostShareableType(ShaderScalarType type) =>
        type != ShaderScalarType.Boolean && type != ShaderScalarType.Struct;

}
