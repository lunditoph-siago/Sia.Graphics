namespace Sia.D3D12.Generators;

internal sealed record NativeEnum(string Name, Dictionary<string, int> Values);

internal sealed record NativeRecord(string Name, Field[] Fields, Field[] Union);

internal sealed record Field(string Name, string Type, long Count);

internal sealed record Parameter(string Name, string Type);

internal sealed record Function(string Name, string Result, Parameter[] Parameters, int Slot = -1);

internal sealed record ComType(string Name, Guid Iid, Function[] Methods);

internal sealed record Export(string Library, Function Signature);

internal sealed record HeaderSet(
    uint SdkVersion,
    NativeEnum[] Enums,
    NativeRecord[] Records,
    Export[] Exports,
    Dictionary<string, ComType[]> Interfaces);
