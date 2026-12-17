using Sia.Shader.Compiler.Spirv;
using Sia.Shader.Compiler.Wgsl;

namespace Sia.Shader.Compiler.Translation;

public static class ShaderTranslator
{
    public static string WgslToWgsl(string source, ShaderTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        target.ValidateForWgsl();
        return WgslWriter.Write(WgslReader.Parse(source), target);
    }

    public static byte[] SpirvToSpirv(ReadOnlySpan<byte> source, ShaderTarget target,
        SpirvReadOptions? readOptions = null, SpirvWriteOptions? writeOptions = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        target.ValidateForSpirv();
        return SpirvWriter.Write(SpirvReader.Parse(source, readOptions), target, writeOptions);
    }

    public static string SpirvToWgsl(ReadOnlySpan<byte> source, ShaderTarget target, SpirvReadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        target.ValidateForWgsl();
        return SpirvReader.ReadForWgsl(source, options) switch {
            SpirvReader.WgslInput.Canonical input => WgslWriter.WriteCanonical(input.Module, target),
            SpirvReader.WgslInput.Structured input => WgslWriter.Write(input.Module, target),
            _ => throw new InvalidOperationException("Unexpected SPIR-V reader result.")
        };
    }

    public static byte[] WgslToSpirv(string source, ShaderTarget target, SpirvWriteOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        target.ValidateForSpirv();
        return SpirvWriter.Write(WgslReader.Parse(source), target, options);
    }
}
