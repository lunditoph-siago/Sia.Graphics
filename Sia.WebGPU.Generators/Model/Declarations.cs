namespace Sia.WebGPU.Generators;

internal sealed record WgpuHeader(
    WgpuEnum[] Enums,
    WgpuHandle[] Handles,
    WgpuStruct[] Structs,
    WgpuCallback[] Callbacks,
    WgpuFunction[] Functions,
    WgpuConstant[] Constants,
    WgpuStructInitializer[] Initializers);

internal sealed record WgpuEnum(string Name, string UnderlyingType, bool IsFlags, WgpuEnumValue[] Values);

internal sealed record WgpuEnumValue(string Name, string Value);

internal sealed record WgpuHandle(string Name);

internal sealed record WgpuStruct(string Name, WgpuField[] Fields);

internal sealed record WgpuField(string Name, string Type);

internal sealed record WgpuCallback(string Name, string ReturnType, WgpuParameter[] Parameters);

internal sealed record WgpuFunction(string Name, string ReturnType, WgpuParameter[] Parameters);

internal sealed record WgpuParameter(string Name, string Type);

internal sealed record WgpuConstant(
    string NativeName, string Name, string Type, string Value, bool IsCompileTimeConstant);

internal sealed record WgpuStructInitializer(string MacroName, string StructName, WgpuInitializerField[] Fields);

internal sealed record WgpuInitializerField(string Name, WgpuInitializerValue Value);

internal abstract record WgpuInitializerValue;

internal sealed record WgpuScalarInitializerValue(string Expression) : WgpuInitializerValue;

internal sealed record WgpuNestedInitializerValue(string StructName, WgpuInitializerField[] Fields) : WgpuInitializerValue;
