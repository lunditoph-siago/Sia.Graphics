namespace Sia.Shader.Compiler.Tests.Fixtures;

public static class IlSemanticCases
{
    public static TheoryData<string, uint, uint> StorageResults => new() {
        { nameof(MemorySemanticsShaders.SwapLoop), 1u, 2u },
        { nameof(MemorySemanticsShaders.SwitchAndContinue), 7u, 11u },
        { nameof(MemorySemanticsShaders.CaptureBeforeWrite), 10u, 18u },
        { nameof(MemorySemanticsShaders.RepeatedHelperCalls), 10u, 66u }
    };
}
