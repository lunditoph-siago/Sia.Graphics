using Sia.Shader.Compiler.Translation.IR;
using Sia.Shader.Compiler.Translation.IR.ControlFlow;
using Sia.Shader.Compiler.Translation.Valid;

namespace Sia.Shader.Compiler.Translation.Back;

public interface IShaderBackend<TPrepared, TArtifact>
{
    public void ValidateInput(Module module, ShaderTarget target);

    public void ValidateInput(CanonicalModule module, ShaderTarget target)
        => ValidateInput(module.Declarations, target);

    public TPrepared Prepare(CanonicalModule module, ShaderTarget target);

    public void ValidatePrepared(TPrepared module, ShaderTarget target);

    public TArtifact Emit(TPrepared module);

    public void ValidateArtifact(TArtifact artifact, ShaderTarget target);
}

public static class ShaderOutputPipeline
{
    public static TArtifact Write<TPrepared, TArtifact>(
        Module input,
        ShaderTarget target,
        IShaderBackend<TPrepared, TArtifact> backend)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(backend);
        backend.ValidateInput(input, target);

        return Emit(CanonicalShaderPipeline.Prepare(input), target, backend);
    }

    public static TArtifact WriteCanonical<TPrepared, TArtifact>(
        CanonicalModule input,
        ShaderTarget target,
        IShaderBackend<TPrepared, TArtifact> backend)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(backend);
        backend.ValidateInput(input, target);
        ModuleValidator.Validate(input);
        return Emit(input, target, backend);
    }

    private static TArtifact Emit<TPrepared, TArtifact>(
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
