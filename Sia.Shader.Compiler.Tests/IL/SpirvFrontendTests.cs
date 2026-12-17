using Sia.Shader.Compiler.Model;

namespace Sia.Shader.Compiler.Tests.IL;

public sealed class SpirvFrontendTests
{
    [Fact]
    public void AnalyzeDiscoversComputeVertexAndFragmentShaders()
    {
        var result = SpirvTestAssembly.Analyze();

        Assert.Empty(result.Diagnostics);
        Assert.Contains(result.Kernels, kernel => kernel.Stage == ShaderStage.Compute);
        Assert.Contains(result.Kernels, kernel => kernel.Stage == ShaderStage.Vertex);
        Assert.Contains(result.Kernels, kernel => kernel.Stage == ShaderStage.Fragment);
    }

    [Fact]
    public void AnalyzePreservesComputeWorkgroupAndParameterAbi()
    {
        var kernel = SpirvTestAssembly.GetKernel(
            typeof(ComputeShaders),
            nameof(ComputeShaders.Synchronize));

        Assert.Equal(new WorkgroupSize(8, 4, 2), kernel.WorkgroupSize);
        Assert.Collection(
            kernel.Parameters,
            parameter => {
                Assert.Equal("values", parameter.Name);
                Assert.Equal(KernelParameterKind.StorageBuffer, parameter.Kind);
                Assert.Equal(ShaderScalarType.Float32, parameter.ScalarType);
            },
            parameter => {
                Assert.Equal("count", parameter.Name);
                Assert.Equal(KernelParameterKind.PushConstant, parameter.Kind);
                Assert.Equal(ShaderScalarType.UInt32, parameter.ScalarType);
            });
    }

    [Fact]
    public void AnalyzePreservesVectorBufferElementTypes()
    {
        var kernel = SpirvTestAssembly.GetKernel(
            typeof(ComputeShaders),
            nameof(ComputeShaders.CopyVectors));

        Assert.Collection(
            kernel.Parameters,
            parameter => {
                Assert.Equal(KernelParameterKind.ReadOnlyStorageBuffer, parameter.Kind);
                Assert.Equal(ShaderScalarType.Float32x4, parameter.ScalarType);
            },
            parameter => {
                Assert.Equal(KernelParameterKind.StorageBuffer, parameter.Kind);
                Assert.Equal(ShaderScalarType.Float32x4, parameter.ScalarType);
            });
    }

    [Fact]
    public void AnalyzeTreatsWorkgroupMemoryAsNonBindingMemory()
    {
        var kernel = SpirvTestAssembly.GetKernel(
            typeof(ComputeShaders),
            nameof(ComputeShaders.AtomicWorkgroup));
        var parameter = Assert.Single(
            kernel.Parameters,
            parameter => parameter.Kind == KernelParameterKind.WorkgroupMemory);

        Assert.Equal(ShaderScalarType.UInt32, parameter.ScalarType);
        Assert.False(parameter.IsResource);
    }

    [Fact]
    public void AnalyzePreservesExplicitRasterInputAndReturnAbi()
    {
        var vertex = SpirvTestAssembly.GetKernel(
            typeof(FullscreenVertexShaders),
            nameof(FullscreenVertexShaders.Vertex));
        var vertexInput = Assert.IsType<StageIoLayout>(
            Assert.Single(vertex.Parameters).StageIoLayout);
        var vertexOutput = Assert.IsType<StageIoLayout>(vertex.ReturnLayout);

        Assert.Equal(KernelParameterKind.StageInput, vertex.Parameters[0].Kind);
        Assert.Collection(
            vertexInput.Fields,
            field => Assert.Equal(StageIoKind.VertexIndex, field.Kind),
            field => Assert.Equal(StageIoKind.InstanceIndex, field.Kind));
        Assert.Collection(
            vertexOutput.Fields,
            field => Assert.Equal(StageIoKind.Position, field.Kind),
            field => {
                Assert.Equal(StageIoKind.Location, field.Kind);
                Assert.Equal(0u, field.Location);
                Assert.Equal(ShaderScalarType.Float32x2, field.Type);
                Assert.Equal(InterpolationMode.Linear, field.Interpolation);
                Assert.Equal(InterpolationSampling.Centroid, field.Sampling);
            },
            field => {
                Assert.Equal(StageIoKind.Location, field.Kind);
                Assert.Equal(1u, field.Location);
                Assert.Equal(ShaderScalarType.UInt32, field.Type);
                Assert.Equal(InterpolationMode.Flat, field.Interpolation);
            });

        var fragment = SpirvTestAssembly.GetKernel(
            typeof(ExplicitFragmentShaders),
            nameof(ExplicitFragmentShaders.Fragment));
        var fragmentInput = Assert.IsType<StageIoLayout>(
            Assert.Single(fragment.Parameters).StageIoLayout);
        var fragmentOutput = Assert.IsType<StageIoLayout>(fragment.ReturnLayout);

        Assert.Contains(fragmentInput.Fields,
            field => field.Kind == StageIoKind.FragmentPosition);
        Assert.Contains(fragmentInput.Fields,
            field => field.Kind == StageIoKind.FrontFacing &&
                field.Type == ShaderScalarType.Boolean);
        Assert.Contains(fragmentOutput.Fields,
            field => field.Kind == StageIoKind.Location);
        Assert.Contains(fragmentOutput.Fields,
            field => field.Kind == StageIoKind.FragmentDepth &&
                field.Type == ShaderScalarType.Float32);
    }
}
