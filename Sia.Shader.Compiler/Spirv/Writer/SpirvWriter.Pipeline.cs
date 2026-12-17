using Sia.Shader.Compiler.Translation.Back;
using Sia.Shader.Compiler.Translation.IR;

namespace Sia.Shader.Compiler.Spirv;

public static partial class SpirvWriter
{
    public static byte[] Write(Module module, ShaderTarget target, SpirvWriteOptions? options = null) => WriteModule(module, target, options).ToBytes();

    public static uint[] WriteWords(Module module, ShaderTarget target, SpirvWriteOptions? options = null) => WriteModule(module, target, options).ToWords();

    private static SpirvBinary WriteModule(Module module, ShaderTarget target, SpirvWriteOptions? options)
        => ShaderOutputPipeline.Write(module, target, options is null ? SpirvBackend.Default : new SpirvBackend(options));
}
