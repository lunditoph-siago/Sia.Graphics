using Sia.Shader.Compiler.Translation.Back;
using Sia.Shader.Compiler.Translation.IR;
using Sia.Shader.Compiler.Translation.IR.ControlFlow;
using Sia.Shader.Compiler.Translation.Valid;

namespace Sia.Shader.Compiler.Spirv;

public static partial class SpirvWriter
{
    public static byte[] Write(Module module, ShaderTarget target, SpirvWriteOptions? options = null) => WriteModule(module, target, options).ToBytes();

    public static uint[] WriteWords(Module module, ShaderTarget target, SpirvWriteOptions? options = null) => WriteModule(module, target, options).ToWords();

    internal static byte[] WriteCanonical(CanonicalModule module, ShaderTarget target, SpirvWriteOptions? options)
    {
        var backend = options is null ? SpirvBackend.Default : new SpirvBackend(options);
        backend.ValidateInput(module, target);
        ModuleValidator.Validate(module);
        return ShaderOutputPipeline.WriteCanonical(module, target, backend).ToBytes();
    }

    private static SpirvBinary WriteModule(Module module, ShaderTarget target, SpirvWriteOptions? options)
        => ShaderOutputPipeline.Write(module, target, options is null ? SpirvBackend.Default : new SpirvBackend(options));
}
