using Sia.Shader.Artifacts;
using Sia.Shader.Layout;
using Sia.Shader.Compiler.Translation.IR;

namespace Sia.Shader.Compiler;

public static class CoroutineExport
{
    public static ComputeStageArtifact Export(this ComputeShaderCompilation stage) =>
        new(stage.EntryPoint, new(stage.WorkgroupSize.X, stage.WorkgroupSize.Y, stage.WorkgroupSize.Z),
            stage.Bindings.Select(static b => new ComputeResource(b.Name, b.Group, b.Binding, b.MinimumSize,
                b.Space == AddressSpace.Storage ? BindingKind.StorageBuffer : BindingKind.UniformBuffer,
                (b.Access & StorageAccess.ReadWrite) switch {
                    StorageAccess.Read => BindingAccess.Read,
                    StorageAccess.Write => BindingAccess.Write,
                    StorageAccess.ReadWrite => BindingAccess.ReadWrite,
                    _ => throw new InvalidDataException($"Missing access for '{b.Name}'.")
                })).ToArray(), stage.Wgsl);

    public static CoroutineArtifact Export(this ComputeCoroutineCompilation coroutine) =>
        new(coroutine.Stages.Select(static stage => stage.Export()).ToArray(), coroutine.Bindings,
            coroutine.FrameStride, coroutine.MaxFrameSize, coroutine.Wavefront?.Export());
}
