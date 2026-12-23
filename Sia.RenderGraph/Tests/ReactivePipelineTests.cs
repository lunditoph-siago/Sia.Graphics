using Sia.Graphics;
using Sia.Graphics.Reactive;
using Sia.Reactive;
using Sia.Shader;
using Sia.Shader.Artifacts;
using Sia.Shader.Layout;
using Xunit;

namespace Sia.RenderGraph.Tests;

public sealed partial class ReactiveRenderGraphTests
{
    private readonly record struct OutputArgs(Slice<BufferId, uint> Values) : IBindings<BufferId, TextureId>
    {
        public static ShaderLayout Layout { get; } = ShaderLayout.Create([
            new(new(2), BindingKind.StorageBuffer, BindingAccess.Write, DataLayout.Create(4, 4, 4, []))
        ]);

        public void Visit<TSink>(scoped ref TSink sink)
            where TSink : IBindingSink<BufferId, TextureId>, allows ref struct
            => sink.Storage(2, Values, Access.Write);
    }

    private readonly record struct OutputBindings(RenderGraphBufferKey Output) : IGraphBindings<OutputArgs>
    {
        public void Declare(RenderGraphPassDeclarationBuilder pass) => pass.Write(Output, RenderGraphBufferUsage.Storage);
        public OutputArgs Resolve(RenderGraphPassContext context) => new(context.GetBuffer<uint>(Output));
    }

    private readonly record struct Empty : IBindings<BufferId, TextureId>, IGraphBindings<Empty>
    {
        public static ShaderLayout Layout { get; } = ShaderLayout.Create([]);
        public void Visit<TSink>(scoped ref TSink sink)
            where TSink : IBindingSink<BufferId, TextureId>, allows ref struct
        { }
        public void Declare(RenderGraphPassDeclarationBuilder pass) { }
        public Empty Resolve(RenderGraphPassContext context) => this;
    }

    private readonly record struct Programs(ComputeProgram<OutputArgs> Compute, RenderProgram<Empty> Render);

    private static ComputeProgram<OutputArgs> CreateCompute()
        => new(new ShaderSet(new ShaderArtifact(ShaderTarget.Wgsl, new("compute", ShaderStage.Compute, new(4, 1, 1)),
            OutputArgs.Layout, "compute"u8, [new(new(2), 1, 3, RegisterClass.None, BindingKind.StorageBuffer, 16)])));

    private static Programs CreatePrograms() => new(CreateCompute(), new(
        new(new ShaderArtifact(ShaderTarget.Wgsl, new("vertex", ShaderStage.Vertex, null), Empty.Layout, "vertex"u8, [])),
        new(new ShaderArtifact(ShaderTarget.Wgsl, new("fragment", ShaderStage.Fragment, null), Empty.Layout, "fragment"u8, []))));

    private static ReactiveNode DeclarePrograms(in Programs programs, ref Hooks hooks)
    {
        var graph = hooks.UseRenderGraph();
        var unused = new RenderGraphBufferKey("unused");
        var color = new RenderGraphTextureKey("color");
        hooks.UseRenderGraphBuffer(graph, s_Input, new("first", 16));
        hooks.UseRenderGraphBufferExport(graph, s_Input);
        hooks.UseRenderGraphBuffer(graph, s_Output, new("second", 16));
        hooks.UseRenderGraphBufferExport(graph, s_Output);
        hooks.UseRenderGraphBuffer(graph, unused, new("unused", 16));
        hooks.UseComputePass(graph, new("first"), programs.Compute, new OutputBindings(s_Input), invocations: 4);
        hooks.UseComputePass(graph, new("second"), programs.Compute, new OutputBindings(s_Output), invocations: 4);
        hooks.UseComputePass(graph, new("unused"), CreateCompute(), new OutputBindings(unused), invocations: 4);
        hooks.UseRenderGraphTexture(graph, color, new("color", RenderGraphTextureFormat.RGBA8Unorm, 4, 4));
        hooks.UseRenderGraphTextureExport(graph, color);
        hooks.UseRenderPass(graph, new("draw"), programs.Render, new Empty(), color, new(3, 1, 0, 0));
        return Sia.Reactive.Reactive.None;
    }

    [Fact]
    public async Task LivePassesSharePipelinesAndRecreateOnlyOnTheNewDevice()
    {
        await using var a = new MemoryDevice();
        await using var b = new MemoryDevice();
        using var world = new World();
        var graph = world.ConfigureRenderGraph(a);
        var mount = world.Mount(DeclarePrograms, CreatePrograms());
        var plan = world.PrepareRenderGraph();
        Assert.Equal(1, plan.CulledPassCount);
        Assert.Equal(0, a.CreatedPipelines);
        world.ExecuteRenderGraph();
        world.ExecuteRenderGraph();
        Assert.Equal(6, a.Recorded);
        Assert.Equal(2, a.CreatedPipelines);
        Assert.Equal(2, a.LivePipelines);
        Assert.Equal(2, a.LiveBuffers);

        world.ConfigureRenderGraph(b);
        Assert.Same(plan, world.PrepareRenderGraph());
        Assert.Equal(0, a.LivePipelines);
        Assert.Equal(0, a.LiveBuffers);
        world.ExecuteRenderGraph();
        Assert.Equal(2, b.CreatedPipelines);
        Assert.Equal(3, b.Recorded);
        mount.Unmount();
        Assert.Empty(world.PrepareRenderGraph().Passes);
        Assert.Equal(0, b.LivePipelines);
        Assert.Equal(0, b.LiveBuffers);
        Assert.Throws<InvalidOperationException>(() => graph.GetExportedBuffer<uint>(s_Output));
    }

    [Fact]
    public async Task FailedPreparationReleasesGraphResourcesAndRetriesWithoutRecompilation()
    {
        await using var device = new MemoryDevice { FailPipeline = 2 };
        using var world = new World();
        world.ConfigureRenderGraph(device);
        world.Mount(DeclarePrograms, CreatePrograms());
        var plan = world.PrepareRenderGraph();
        Assert.Throws<NotSupportedException>(() => world.ExecuteRenderGraph());
        Assert.Equal(0, device.LiveBuffers);
        Assert.Equal(0, device.LivePipelines);
        Assert.Equal(0, device.Submissions);
        world.ExecuteRenderGraph();
        Assert.Equal(2, device.LivePipelines);
        Assert.Same(plan, world.PrepareRenderGraph());
    }

    [Fact]
    public async Task UnmountedPipelinesStayAliveUntilTheLastSubmissionFinishes()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var device = new MemoryDevice { Completion = completion.Task };
        using var world = new World();
        world.ConfigureRenderGraph(device);
        var mount = world.Mount(DeclarePrograms, CreatePrograms());
        try {
            world.ExecuteRenderGraph();
            mount.Unmount();
            world.PrepareRenderGraph();
            Assert.Equal(2, device.LivePipelines);
            Assert.Equal(2, device.LiveBuffers);
        }
        finally {
            completion.TrySetResult();
        }
        using var next = device.Queue.Begin();
        Assert.Equal(0, device.LivePipelines);
        Assert.Equal(0, device.LiveBuffers);
    }

    private sealed partial class MemoryDevice
    {
        public int FailPipeline { get; init; }
        public int CreatedPipelines { get; private set; }
        public int LivePipelines { get; private set; }
        protected override ShaderTarget Target => ShaderTarget.Wgsl;

        protected override NativePipeline CreateComputeCore(ShaderArtifact shader) => CreateNative(false);
        protected override NativePipeline CreateRenderCore(ShaderArtifact vertex, ShaderArtifact fragment, Format color)
        {
            Assert.Equal(Format.Rgba8Unorm, color);
            return CreateNative(true);
        }

        private NativePipeline CreateNative(bool draw)
        {
            if (++CreatedPipelines == FailPipeline) throw new NotSupportedException();
            LivePipelines++;
            return new TestPipeline(this, draw);
        }

        private sealed class TestPipeline(MemoryDevice device, bool draw) : NativePipeline
        {
            public override IDisposable? Bind(List<Action> commands,
                ReadOnlySpan<BoundResource> resources, RenderTarget? target)
            {
                Assert.Equal(draw, target.HasValue);
                if (target is { } color) {
                    Assert.True(resources.IsEmpty);
                    Assert.Equal(device.Id, color.Color.Id.Device);
                }
                else {
                    Assert.Equal(1, resources.Length);
                    Assert.Equal(2, resources[0].Info.Slot.Index);
                    Assert.Equal(device.Id, resources[0].Buffer.Id.Device);
                    Assert.Equal(16UL, resources[0].Buffer.Length);
                }
                return null;
            }

            public override void Dispose() => device.LivePipelines--;
        }
    }
}
