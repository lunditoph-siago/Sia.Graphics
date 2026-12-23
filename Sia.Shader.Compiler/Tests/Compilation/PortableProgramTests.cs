using Sia.Shader.Artifacts;
using Sia.Shader.Layout;
using Target = Sia.Shader.Artifacts.ShaderTarget;

namespace Sia.Shader.Compiler.Tests.Compilation;

public sealed class PortableProgramTests
{
    private static PortableProgram Compile(string method) =>
        PortableProgram.Compile(File.ReadAllBytes(SpirvTestAssembly.Path),
            File.ReadAllBytes(typeof(Gpu).Assembly.Location), SpirvTestAssembly.GetKernel(typeof(ComputeShaders), method));

    [Fact]
    public void EmittingTargetsInDifferentOrdersPreservesTheModuleAndBindings()
    {
        var first = Compile(nameof(ComputeShaders.CopyVectors));
        var second = Compile(nameof(ComputeShaders.CopyVectors));
        var a = Assert.Single(first.Stages);
        var b = Assert.Single(second.Stages);
        var wgsl = a.WriteWgsl();
        var spirv = a.WriteSpirv();
        var hlsl = a.WriteHlsl();
        Assert.Equal(hlsl, b.WriteHlsl());
        Assert.Equal(spirv, b.WriteSpirv());
        Assert.Equal(wgsl, b.WriteWgsl());
        Assert.Contains("StructuredBuffer<float4>", hlsl);
        Assert.Contains("RWStructuredBuffer<float4>", hlsl);
        Assert.Equal([RegisterClass.ShaderResource, RegisterClass.UnorderedAccess],
            first.GetBindings(Target.Dxil).Select(binding => binding.Register));
        Assert.All(first.GetBindings(Target.SpirV), binding => Assert.Equal(RegisterClass.None, binding.Register));
        Assert.True(first.Layout.Matches(second.Layout));
        Assert.All(first.Layout.GetBindings().ToArray(), binding => Assert.Equal(16, binding.Data!.Stride));
    }

    [Fact]
    public void PackedParametersKeepAuthorOrderAndShareOneUniformBlock()
    {
        var program = Compile(nameof(ComputeShaders.CopyWithPackedParameters));
        Assert.Equal(["a", "source", "b", "c", "destination", "d", "e"], program.ArgumentOrder);
        var block = Assert.Single(program.Resources, r => r.Binding.Kind == BindingKind.UniformBuffer);
        Assert.Equal(32, block.Binding.Data!.ByteSize);
        Assert.Equal([0, 4, 8, 12, 16], block.Scalars.Select(scalar => scalar.ByteOffset));
        Assert.Equal(RegisterClass.ConstantBuffer, program.GetBindings(Target.Dxil)[block.Binding.Slot.Index].Register);
    }
}
