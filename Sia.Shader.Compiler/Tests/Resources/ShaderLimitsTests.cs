using Sia.Shader.Artifacts;
using Sia.Shader.Compiler.Legalization;
using Sia.Shader.Layout;
using static Sia.Shader.Artifacts.ShaderVisibility;
using static Sia.Shader.Layout.BindingKind;

namespace Sia.Shader.Compiler.Tests.Resources;

public sealed class ShaderLimitsTests
{
    [Fact]
    public void LinkedStagesReserveSharedSlotsBeforeFlexibleLocalBindings()
    {
        var limits = new ShaderLimits { MaxStorageBuffersPerShaderStage = 1, MaxUniformBuffersPerShaderStage = 1 };
        var kinds = ShaderLegalizationPlanner.ResolveBuffers([
            new("local", Vertex, 16, 16),
            new("shared", Vertex | Fragment, 16, 16),
            new("packed", Fragment, null, 16)
        ], new(limits));

        Assert.Equal(new[] { UniformBuffer, StorageBuffer, UniformBuffer }, kinds);
    }

    [Fact]
    public void StageSpecificLimitsAndMandatoryFallbacksAreAtomic()
    {
        var limits = new ShaderResourceLimits {
            MaxStorageBuffersPerShaderStage = 1,
            MaxStorageBuffersInVertexStage = 0,
            MaxUniformBuffersPerShaderStage = 1,
            MaxStorageBufferBindingSize = 32
        };
        var budget = limits.CreateBudget();
        Assert.False(budget.TryReserve(Vertex | Fragment, StorageBuffer, 4));
        Assert.True(budget.TryReserve(Fragment, StorageBuffer, 4));
        Assert.False(budget.TryReserve(Compute, StorageBuffer, 33));
        Assert.True(budget.TryReserve(Compute, StorageBuffer, 32));
        var kinds = ShaderLegalizationPlanner.ResolveBuffers([
            new("fragment", Fragment, 4, 16),
            new("shared", Vertex | Fragment, 4, 16)
        ], limits);
        Assert.Equal(new[] { StorageBuffer, UniformBuffer }, kinds);
        Assert.Throws<InvalidDataException>(() => ShaderLegalizationPlanner.ResolveBuffers([
            new("writable", Vertex | Fragment, 4, null)
        ], limits));
    }

    [Fact]
    public void PipelineValidationChecksBothStagesAndPackedBytesWithoutChangingTheArtifact()
    {
        var data = DataLayout.Create(16, 16, 16, [new("value", ScalarKind.Float32, 1, 0)]);
        var layout = ShaderLayout.Create([
            new(new(1), UniformBuffer, BindingAccess.Read, data),
            new(new(9), UniformBuffer, BindingAccess.Read, data)
        ]);
        var artifact = new ShaderArtifact(Artifacts.ShaderTarget.Wgsl, new("main", ShaderStage.Vertex, null),
            layout, "test"u8, [
                new(new(1), 0, 0, RegisterClass.None, UniformBuffer, 4, Vertex | Fragment),
                new(new(9), 1, 0, RegisterClass.None, UniformBuffer, 4, Fragment)
            ]);
        var limits = new ShaderLimits { MaxUniformBuffersPerShaderStage = 1 };
        Assert.Throws<NotSupportedException>(() => limits.ValidateBindings(artifact));
        var small = limits with { MaxUniformBuffersPerShaderStage = 2, MaxUniformBufferBindingSize = 8 };
        Assert.Throws<NotSupportedException>(() => small.ValidateBindings(artifact));
        (small with { MaxUniformBufferBindingSize = 16 }).ValidateBindings(artifact);
        Assert.Equal(UniformBuffer, artifact.Bindings.Span[1].Kind);
    }
}
