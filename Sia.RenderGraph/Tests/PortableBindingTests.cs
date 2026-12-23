using Sia.Graphics;
using Sia.Shader;
using Sia.Shader.Artifacts;
using Sia.Shader.Layout;
using Xunit;

namespace Sia.RenderGraph.Tests;

public sealed partial class ReactiveRenderGraphTests
{
    [Fact]
    public async Task IncompatibleStagesAndTargetsFailBeforeCreatingNativePipelines()
    {
        await using var device = new MemoryDevice();
        var wrongLayout = new ComputeProgram<Empty>(CreateCompute().Shader);
        Assert.Throws<ArgumentException>(() => device.CreateComputePipeline(wrongLayout));
        var missing = new ComputeProgram<Empty>(new(new ShaderArtifact(ShaderTarget.SpirV,
            new("kernel", ShaderStage.Compute, new(1, 1, 1)), Empty.Layout, [1], [])));
        Assert.Throws<NotSupportedException>(() => device.CreateComputePipeline(missing));
        var wrongStage = new ComputeProgram<Empty>(CreatePrograms().Render.Fragment);
        Assert.Throws<ArgumentException>(() => device.CreateComputePipeline(wrongStage));
        Assert.Equal(0, device.CreatedPipelines);
    }

    [Fact]
    public async Task RejectsUndersizedSlicesAndForeignPipelinesBeforeBinding()
    {
        await using var device = new MemoryDevice();
        await using var other = new MemoryDevice();
        using var pipeline = device.CreateComputePipeline(CreateCompute());
        using var foreign = other.CreateComputePipeline(CreateCompute());
        using var buffer = device.CreateBuffer(new(16, BufferUsage.Storage));
        var view = buffer.Slice<uint>();
        using (var batch = device.Queue.Begin()) {
            Assert.True(batch.TryCompute(out var compute));
            Assert.Throws<ArgumentException>(() =>
                compute.Dispatch(pipeline.Pipeline, new OutputArgs(view.Subslice(0, 2)), invocations: 2));
            Assert.Throws<InvalidOperationException>(() => batch.Submit());
        }
        using (var batch = device.Queue.Begin()) {
            Assert.True(batch.TryCompute(out var compute));
            Assert.Throws<ArgumentException>(() =>
                compute.Dispatch(foreign.Pipeline, new OutputArgs(view), invocations: 4));
        }
        Assert.Equal(0, device.Recorded);
        Assert.Equal(0, device.Submissions);
    }

    [Fact]
    public void RoundsInvocationCountsWithoutOverflow()
    {
        var group = new WorkgroupSize(64, 1, 1);
        Assert.Equal(new Grid(0, 1, 1), group.Groups(0));
        Assert.Equal(new Grid(2, 1, 1), group.Groups(65));
        Assert.Equal(new Grid(1u << 26, 1, 1), group.Groups(uint.MaxValue));
        Assert.Throws<ArgumentException>(() => new WorkgroupSize(8, 8, 1).Groups(10));
    }
}
