using System.Text;
using Sia.Shader.Compiler;
using Sia.Shader.Compiler.Legalization;
using Sia.Shader.Compiler.Model;
using Sia.Shader.Compiler.Spirv;
using Sia.Shader.Compiler.Translation;
using Sia.Shader.Compiler.Translation.Legalization;
using Sia.Spirv.Compiler.LLVM;

namespace Sia.Spirv.Compiler.Compilation;

internal sealed class LlvmShaderBackend(LlvmToolchain toolchain, SpirvManifestToolchain versions) : IOfflineShaderBackend
{
    public SpirvManifestToolchain Versions { get; } = versions;

    public static IOfflineShaderBackend Open(SpirvFileCompilationRequest request)
    {
        var toolchain = LlvmToolchain.Locate(request.ToolchainDirectory);
        var versions = new SpirvManifestToolchain(
            toolchain.GetLlvmVersion(),
            toolchain.GetSpirvToolsVersion(),
            request.EmitWgsl ? GetShaderTranslatorVersion() : null,
            request.EmitWgsl ? ShaderArtifactStore.CompilerSha256 : null);
        return new LlvmShaderBackend(toolchain, versions);
    }

    public void Compile(
        SpirvFileCompilationRequest request,
        ShaderKernel kernel,
        KernelAbiLayout layout,
        ShaderArtifactPaths paths)
    {
        var target = request.Target;
        var module = new LlvmIrEmitter().Emit(request.AssemblyPath, kernel, layout);
        File.WriteAllText(paths.RawLlvm, module.Text, new UTF8Encoding(false));
        try {
            toolchain.Optimize(
                paths.RawLlvm,
                paths.Llvm,
                request.OptimizationLevel,
                request.LlvmPasses);
            toolchain.Compile(
                paths.Llvm,
                paths.Spirv,
                request.OptimizationLevel,
                target,
                kernel.Stage);
            toolchain.Validate(paths.Spirv, target.Spirv.Environment);
            if (target.KernelAbi == KernelAbi.WebGpu) {
                toolchain.OptimizeForWebGpu(paths.Spirv);
            }
            SpirvResourceAccessLowering.Rewrite(paths.Spirv, kernel, layout);
            ShaderTargetValidator.ValidateBinary(SpirvBinary.Parse(File.ReadAllBytes(paths.Spirv)), target);
            toolchain.Validate(paths.Spirv, target.Spirv.Environment);
            if (request.EmitWgsl) {
                ConvertToWgsl(paths.Spirv, paths.Wgsl, target);
            }
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException) {
            throw new ShaderCompilationException(
                $"Failed to compile '{kernel.QualifiedName}':{Environment.NewLine}{exception.Message}");
        }
        finally {
            File.Delete(paths.RawLlvm);
        }
    }

    private static void ConvertToWgsl(string spirvPath, string wgslPath, ShaderTarget target)
    {
        var temporaryPath = $"{wgslPath}.tmp.wgsl";
        try {
            var wgsl = ShaderTranslator.SpirvToWgsl(File.ReadAllBytes(spirvPath), target);
            File.WriteAllText(temporaryPath, wgsl);
            File.Move(temporaryPath, wgslPath, true);
        }
        catch (ShaderException exception) {
            throw new InvalidDataException($"Managed WGSL translation failed: {exception.Message}", exception);
        }
        finally {
            File.Delete(temporaryPath);
        }
    }

    private static string GetShaderTranslatorVersion()
    {
        var assembly = typeof(ShaderTranslator).Assembly.GetName();
        return $"{assembly.Name}/{assembly.Version}";
    }
}
