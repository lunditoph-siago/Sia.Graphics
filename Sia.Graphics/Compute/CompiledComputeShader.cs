using Sia.RenderGraph;
using Sia.Shader.Compiler;
using Sia.Shader.Compiler.Model;
using Sia.Shader.Compiler.Translation.IR;

namespace Sia.Graphics.Compute;

public readonly record struct ComputeBufferBinding(
    string Name,
    uint Binding,
    uint MinimumSize,
    RenderGraphBufferUsage Usage,
    RenderGraphAccess Access);

public sealed class CompiledComputeShader
{
    internal CompiledComputeCoroutine? Wavefront { get; init; }
    public ComputeShaderCompilation Compilation { get; }
    public ComputeKernel Kernel { get; }
    public string EntryPoint => Compilation.EntryPoint;
    public WorkgroupSize WorkgroupSize => Compilation.WorkgroupSize;
    public IReadOnlyList<ComputeBufferBinding> Bindings { get; }
    public IReadOnlyList<ComputeScalarParameter> Scalars => Compilation.Scalars;
    public ReadOnlyMemory<byte> Spirv => Compilation.Spirv;
    public string Wgsl => Compilation.Wgsl;

    public static CompiledComputeShader Compile(ShaderCompilationRequest request)
        => new(new ShaderCompiler().CompileCompute(request));

    public static CompiledComputeShader FromModule(Module module, ShaderTarget target,
        IReadOnlyDictionary<string, double>? constants = null)
        => new(ComputeShaderCompilation.FromModule(module, target, constants));

    public CompiledComputeShader(ComputeShaderCompilation compilation)
    {
        ArgumentNullException.ThrowIfNull(compilation);
        Compilation = compilation;
        var bindings = new ComputeBufferBinding[compilation.Bindings.Length];
        var parameters = new ComputeParameter[bindings.Length];
        for (var i = 0; i < bindings.Length; ++i) {
            var binding = compilation.Bindings[i];
            if (binding.Group != 0)
                throw new NotSupportedException($"Expected group zero for '{binding.Name}'.");
            var usage = binding.Space == AddressSpace.Uniform
                ? RenderGraphBufferUsage.Uniform : RenderGraphBufferUsage.Storage;
            var access = binding.Access switch {
                StorageAccess.Read => RenderGraphAccess.Read,
                StorageAccess.Write => RenderGraphAccess.Write,
                StorageAccess.ReadWrite => RenderGraphAccess.ReadWrite,
                _ => throw new NotSupportedException($"Unknown access for '{binding.Name}'.")
            };
            bindings[i] = new(binding.Name, binding.Binding, binding.MinimumSize, usage, access);
            parameters[i] = new(access, usage);
        }
        Kernel = new(EntryPoint, parameters);
        Bindings = Array.AsReadOnly(bindings);
    }
}
