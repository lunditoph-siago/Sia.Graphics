using Sia.Shader.Compiler.IL;
using Sia.Shader.Compiler.Spirv;
using Sia.Shader.Compiler.Translation;

namespace Sia.Shader.Compiler.Tests.IL;

public sealed class RuntimeRefLocalTests
{
    [Theory]
    [InlineData(nameof(RefLocalShaders.CapturedAlias), 8u, 9u)]
    [InlineData(nameof(RefLocalShaders.Loop), 8u, 5u)]
    [InlineData(nameof(RefLocalShaders.FunctionLocal), 10u, 10u)]
    [InlineData(nameof(RefLocalShaders.AtomicStorage), 10u, 10u)]
    public void RefLocalsPreserveReadsWritesAndRebinding(string method, uint first, uint second)
    {
        string wgsl = ShaderTranslator.SpirvToWgsl(Compile(method), ShaderTarget.Default);
        Assert.Equal(new[] { first, second }, WgslFixtureInterpreter.Execute(wgsl).Memory);
    }

    [SpirvToolchainTheory]
    [Trait("Category", "Toolchain")]
    [InlineData(nameof(RefLocalShaders.Loop))]
    [InlineData(nameof(RefLocalShaders.AtomicStorage))]
    public void RefLocalsProduceValidSpirv(string method)
        => SpirvTestToolchain.Validate(Compile(method));

    [Fact]
    public void RefLocalCannotChangeAddressSpaces()
    {
        var error = Assert.Throws<InvalidDataException>(() => Compile(nameof(RefLocalShaders.MixedAddressSpaces)));
        Assert.Contains("same address space and access", error.Message);
    }

    internal static byte[] Compile(string methodName, ShaderTarget? target = null)
    {
        var template = SpirvTestAssembly.GetKernel(typeof(MemorySemanticsShaders), nameof(MemorySemanticsShaders.SwapLoop));
        var method = typeof(RefLocalShaders).GetMethod(methodName)!;
        var bytes = method.GetMethodBody()!.GetILAsByteArray()!;
        var graph = CilControlFlowGraph.Decode(bytes);
        var kernel = template with { DeclaringType = typeof(RefLocalShaders).FullName!, Name = methodName,
            MetadataToken = method.MetadataToken, ControlFlowGraph = graph };
        var request = new ShaderCompilationRequest(File.ReadAllBytes(SpirvTestAssembly.Path), method.MetadataToken,
            File.ReadAllBytes(typeof(Gpu).Assembly.Location)) { Target = target ?? ShaderTarget.Default };
        return SpirvWriter.Write(new ShaderCompiler().CompileModule(request, kernel), request.Target);
    }
}
