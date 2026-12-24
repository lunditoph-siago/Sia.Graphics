using Sia.Shader.Compiler.Translation.IR;
using Sia.Shader.Compiler.Translation.IR.ControlFlow;

namespace Sia.Shader.Compiler.Translation.Back;

internal interface IShaderBackend<TPrepared, TArtifact>
{
    public void ValidateInput(Module module, ShaderTarget target);

    public TPrepared Prepare(CanonicalModule module, ShaderTarget target);

    public void ValidatePrepared(TPrepared module, ShaderTarget target);

    public TArtifact Emit(TPrepared module);

    public void ValidateArtifact(TArtifact artifact, ShaderTarget target);
}

internal static class ShaderOutputPipeline
{
    public static TArtifact Write<TPrepared, TArtifact>(
        Module input,
        ShaderTarget target,
        IShaderBackend<TPrepared, TArtifact> backend)
    {
        ArgumentNullException.ThrowIfNull(target);
        backend.ValidateInput(input, target);

        return WriteCanonical(CanonicalShaderPipeline.Prepare(input), target, backend);
    }

    internal static TArtifact WriteCanonical<TPrepared, TArtifact>(
        CanonicalModule input,
        ShaderTarget target,
        IShaderBackend<TPrepared, TArtifact> backend)
    {
        var prepared = backend.Prepare(input, target);
        backend.ValidatePrepared(prepared, target);

        var artifact = backend.Emit(prepared);
        backend.ValidateArtifact(artifact, target);
        return artifact;
    }
}
