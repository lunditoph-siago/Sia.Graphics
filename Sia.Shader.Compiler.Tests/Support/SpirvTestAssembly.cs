using Sia.Shader.Compiler.Model;
using Sia.Shader.Compiler.Spirv;

namespace Sia.Shader.Compiler.Tests.Support;

internal static class SpirvTestAssembly
{
    public static string Path => typeof(SpirvTestAssembly).Assembly.Location;

    public static CilFrontendResult Analyze() => new CilFrontend().Analyze(Path);

    public static ShaderKernel GetKernel(Type declaringType, string methodName)
    {
        var qualifiedName = $"{declaringType.FullName}.{methodName}";
        return Assert.Single(
            Analyze().Kernels,
            kernel => kernel.QualifiedName == qualifiedName);
    }

    internal static byte[] CompileRuntime(Type declaringType, string methodName, ShaderTarget? target = null)
    {
        var method = declaringType.GetMethod(methodName)
            ?? throw new ArgumentException($"Missing shader method '{methodName}'.", nameof(methodName));
        var module = new ShaderCompiler().CompileModule(new(
            File.ReadAllBytes(Path), method.MetadataToken, File.ReadAllBytes(typeof(Gpu).Assembly.Location)));
        return SpirvWriter.Write(module, target ?? ShaderTarget.Default);
    }
}
