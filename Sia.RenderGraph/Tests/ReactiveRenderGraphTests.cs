using System.Runtime.InteropServices;
using Sia.Graphics;
using Sia.Graphics.Reactive;
using Sia.Reactive;
using Sia.Shader.Layout;
using Xunit;
using static Sia.RenderGraph.RenderGraphBufferUsage;

namespace Sia.RenderGraph.Tests;

public sealed partial class ReactiveRenderGraphTests
{
    private static readonly RenderGraphBufferKey s_Input = new("input");
    private static readonly RenderGraphBufferKey s_Output = new("output");
    private static readonly RenderGraphPassKey s_Transfer = new("transfer");
    private static readonly BufferDesc s_Source = new(16, BufferUsage.CopySrc | BufferUsage.CopyDst);

    private readonly record struct Props(IBufferOwner Buffer, RenderGraphPassHandler Copy);

    private static ReactiveNode Declare(in Props props, ref Hooks hooks)
    {
        var graph = hooks.UseRenderGraph();
        hooks.UseImportedRenderGraphBuffer(graph, s_Input, new("input", 16, CopySource));
        hooks.UseImportedRenderGraphBufferBinding(graph, s_Input, props.Buffer);
        hooks.UseRenderGraphBuffer(graph, s_Output, new("output", 16));
        hooks.UseRenderGraphBufferExport(graph, s_Output, MapRead);
        hooks.UseRenderGraphPass(graph, s_Transfer, "copy", static p =>
            p.Read(s_Input, CopySource, new(4, 8)).Write(s_Output, CopyDestination, new(8, 8)));
        hooks.UseRenderGraphPassHandler(graph, s_Transfer, props.Copy);
        return Sia.Reactive.Reactive.None;
    }

    private static void Copy(RenderGraphPassContext pass)
        => pass.Copy(s_Input, s_Output, 8, sourceByteOffset: 4, destinationByteOffset: 8);

    [Fact]
    public async Task ScheduledGraphFlushesHooksBeforeSubmission()
    {
        await using var device = new MemoryDevice();
        using var buffer = device.CreateBuffer(s_Source);
        using var world = new World();
        var graph = world.ConfigureRenderGraph(device);
        using var stage = SystemChain.Empty.AddRenderGraph().CreateStage(world);
        var mount = world.Mount(Declare, new Props(buffer, Copy));
        stage.Tick();
        Assert.Equal(1, device.Recorded);
        Assert.Equal(1UL, graph.ExecutionCount);
        Assert.NotNull(graph.LastSubmission);
        mount.Unmount();
        stage.Tick();
        Assert.Equal(1, device.Recorded);
        Assert.Equal(1, device.LiveBuffers);
    }

    [Fact]
    public async Task OneMountRebindsItsImportAndReusesThePlanAcrossDevices()
    {
        await using var first = new MemoryDevice();
        await using var second = new MemoryDevice();
        using var a = first.CreateBuffer(s_Source);
        using var b = second.CreateBuffer(s_Source);
        using var world = new World();
        var graph = world.ConfigureRenderGraph(first);
        var mount = world.Mount(Declare, new Props(a, Copy));
        var plan = world.PrepareRenderGraph();

        async Task<Ticket> Run(IGraphicsDevice device, IBufferOwner buffer, uint value)
        {
            var ready = device.Upload(buffer.Slice<uint>(), new uint[] { 1, value, value + 1, 2 });
            var ticket = world.ExecuteRenderGraph([ready]);
            var result = new uint[4];
            await device.ReadAsync(graph.GetExportedBuffer<uint>(s_Output), result, ticket);
            Assert.Equal(new uint[] { 0, 0, value, value + 1 }, result);
            return ticket;
        }

        await Run(first, a, 17);
        var stale = graph.GetExportedBuffer<uint>(s_Output).Id;
        var old = await Run(first, a, 33);
        Assert.Equal(stale, graph.GetExportedBuffer<uint>(s_Output).Id);
        Assert.Same(graph, world.ConfigureRenderGraph(second));
        Assert.Throws<ArgumentException>(() => first.GetBuffer(stale));
        Assert.Throws<ArgumentException>(() => second.IsComplete(old));
        Assert.Throws<InvalidOperationException>(() => world.ExecuteRenderGraph());
        Assert.Equal(0, second.Submissions);
        mount.Update(new(b, Copy));
        var current = await Run(second, b, 57);
        Assert.Throws<ArgumentException>(() => first.IsComplete(current));
        Assert.Throws<ArgumentException>(() => second.GetBuffer(a.Id));
        Assert.Same(plan, world.PrepareRenderGraph());
        Assert.Equal(1, graph.CompilationCount);
        Assert.Equal(3UL, graph.ExecutionCount);

        mount.Unmount();
        Assert.Empty(world.PrepareRenderGraph().Passes);
        Assert.Throws<InvalidOperationException>(() => graph.GetExportedBuffer<uint>(s_Output));
        Assert.Equal(1, first.LiveBuffers);
        Assert.Equal(1, second.LiveBuffers);
    }

    [Fact]
    public async Task HandlerFailureAbortsTheBatchAndAllowsRetry()
    {
        await using var device = new MemoryDevice();
        using var buffer = device.CreateBuffer(s_Source);
        using var world = new World();
        var graph = world.ConfigureRenderGraph(device);
        var spare = new RenderGraphBufferKey("spare");
        var registration = graph.RegisterBuffer(spare, new("spare", 16));
        world.Mount(Declare, new Props(buffer, pass => {
            Copy(pass);
            if (registration.IsRegistered) registration.Dispose();
        }));

        Assert.Throws<InvalidOperationException>(() => world.ExecuteRenderGraph());
        Assert.Equal(1, device.Recorded);
        Assert.Equal(0, device.Submissions);
        Assert.Equal(0UL, graph.ExecutionCount);
        Assert.Null(graph.LastSubmission);
        Assert.True(registration.IsRegistered);
        registration.Dispose();
        Assert.Throws<KeyNotFoundException>(() => graph.GetBufferHandle(spare));
        var ticket = world.ExecuteRenderGraph();
        Assert.Equal(ticket, graph.LastSubmission);
        Assert.Equal(1, device.Submissions);
    }

    [Theory]
    [InlineData(0, 8)]
    [InlineData(8, 8)]
    [InlineData(4, 4)]
    public async Task CopyMustStayWithinBothDeclaredRanges(int from, int to)
    {
        await using var device = new MemoryDevice();
        using var buffer = device.CreateBuffer(s_Source);
        using var world = new World();
        var graph = world.ConfigureRenderGraph(device);
        world.Mount(Declare, new Props(buffer, pass => pass.Copy(s_Input, s_Output, 8, (ulong)from, (ulong)to)));

        Assert.Throws<InvalidOperationException>(() => world.ExecuteRenderGraph());
        Assert.Equal(0, device.Recorded);
        Assert.Equal(0, device.Submissions);
    }

    [Fact]
    public async Task FailedAllocationRollsBackOnlyTheGraphOwnedBuffers()
    {
        await using var device = new MemoryDevice();
        using var input = device.CreateBuffer(s_Source);
        using var graph = new RenderGraphRegistry();
        graph.Configure(device);
        var extra = new RenderGraphBufferKey("extra");
        graph.RegisterImportedBuffer(s_Input, new("input", 16, CopySource));
        graph.BindImportedBuffer(s_Input, input);
        foreach (var key in new[] { s_Output, extra }) {
            graph.RegisterBuffer(key, new(key.Value, 16));
            graph.RegisterBufferExport(key, MapRead);
        }
        graph.RegisterPass(s_Transfer, "copy", p =>
            p.Read(s_Input, CopySource).Write(s_Output, CopyDestination).Write(extra, CopyDestination));
        graph.BindPassHandler(s_Transfer, pass => {
            pass.Copy(s_Input, s_Output, 16);
            pass.Copy(s_Input, extra, 16);
        });

        device.FailOnAllocation = 3;
        Assert.Throws<OutOfMemoryException>(() => graph.Execute());
        Assert.Equal(1, device.LiveBuffers);
        Assert.Equal(0, device.Submissions);
        graph.Execute();
        Assert.Equal(3, device.LiveBuffers);
        Assert.Equal(1, device.Submissions);
    }

    [Fact]
    public async Task EarlierTicketCompletesIndependentlyOfLaterWork()
    {
        await using var device = new MemoryDevice();
        var a = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var b = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try {
            device.Completion = a.Task;
            using var first = device.Begin();
            var earlier = first.Submit();
            device.Completion = b.Task;
            using var second = device.Begin();
            var later = second.Submit();
            Assert.False(device.IsComplete(earlier));
            a.SetResult();
            Assert.True(device.IsComplete(earlier));
            Assert.True(device.WaitAsync(earlier).IsCompletedSuccessfully);
            using var cancellation = new CancellationTokenSource();
            var waiting = device.WaitAsync(later, cancellation.Token);
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await waiting);
            Assert.False(device.IsComplete(later));
            b.SetResult();
            await device.WaitAsync(later);
        }
        finally {
            a.TrySetResult();
            b.TrySetResult();
        }
    }

    private readonly record struct KernelArgs(Slice<BufferId, uint> Values, Action VisitOnce) : IBindings<BufferId, TextureId>
    {
        public static ShaderLayout Layout { get; } = ShaderLayout.Create([
            new(new(0), BindingKind.StorageBuffer, BindingAccess.ReadWrite, DataLayout.Create(4, 4, 4, []))
        ]);

        public void Visit<TSink>(scoped ref TSink sink)
            where TSink : IBindingSink<BufferId, TextureId>, allows ref struct
        {
            VisitOnce();
            sink.Storage(0, Values, Access.ReadWrite);
        }
    }

    [Fact]
    public async Task GraphAndDeviceValidateTheSameVisitBeforeBinding()
    {
        await using var device = new MemoryDevice();
        using var buffer = device.CreateBuffer(new(16, BufferUsage.Storage));
        using var graph = new RenderGraphRegistry();
        graph.Configure(device);
        var visits = 0;
        var binds = 0;
        using var owner = device.BindCompute<KernelArgs>(new(1, 1, 1),
            (List<Action> commands, in KernelArgs args) => binds++);
        graph.RegisterImportedBuffer(s_Input, new("input", 16, Storage));
        graph.BindImportedBuffer(s_Input, buffer);
        graph.RegisterPass(s_Transfer, "dispatch", static p =>
            p.ReadWrite(s_Input, Storage, new(0, 8)).MarkSideEffect(), RenderGraphPassKind.Compute);
        var length = 4UL;
        graph.BindPassHandler(s_Transfer, pass => pass.Dispatch(owner.Pipeline,
            new KernelArgs(pass.GetBuffer<uint>(s_Input).Subslice(0, length), () => visits++), new(1, 1, 1)));

        Assert.Throws<InvalidOperationException>(() => graph.Execute());
        Assert.Equal(0, binds);
        Assert.Equal(1, visits);
        length = 2;
        graph.Execute();
        Assert.Equal(1, binds);
        Assert.Equal(2, visits);
        Assert.Equal(1, device.Submissions);
    }

    private readonly record struct CatchFailure(ComputePipeline<KernelArgs> Pipeline, KernelArgs Args) : IComputeJob
    {
        public void Record<TCommands>(scoped ref TCommands commands)
            where TCommands : IComputeCommands, allows ref struct
        {
            try {
                commands.Dispatch(Pipeline, Args, new(1, 1, 1));
            }
            catch (ApplicationException) { }
        }
    }

    [Fact]
    public async Task CaughtNativeBindingFailureCannotSubmitPartialCommands()
    {
        await using var device = new MemoryDevice();
        using var buffer = device.CreateBuffer(new(16, BufferUsage.Storage));
        using var owner = device.BindCompute<KernelArgs>(new(1, 1, 1),
            static (List<Action> commands, in KernelArgs args) => throw new ApplicationException());
        using var batch = device.Begin();
        Assert.True(batch.TryCompute(out var compute));
        compute.Compute(new CatchFailure(owner.Pipeline, new(buffer.Slice<uint>(), static () => { })));
        Assert.Throws<InvalidOperationException>(() => batch.Submit());
        Assert.Equal(0, device.Submissions);
    }

    private sealed partial class MemoryDevice : GraphicsDevice<byte[], List<Action>, byte[]>
    {
        private int _allocations;
        public int FailOnAllocation { get; set; }
        public int LiveBuffers { get; private set; }
        public int Submissions { get; private set; }
        public int Recorded { get; private set; }
        public Task Completion { get; set; } = Task.CompletedTask;
        public override Limits Limits => new(1024, 4, 4, 1, 1, 1);

        protected override byte[] CreateBufferCore(in BufferDesc desc)
        {
            if (++_allocations == FailOnAllocation) throw new OutOfMemoryException();
            LiveBuffers++;
            return new byte[desc.ByteLength];
        }

        protected override void DestroyBufferCore(byte[] buffer) => LiveBuffers--;

        protected override void UploadCore(byte[] buffer, ulong byteOffset, scoped ReadOnlySpan<byte> data)
            => data.CopyTo(buffer.AsSpan((int)byteOffset));

        protected override ValueTask ReadCoreAsync<T>(
            byte[] buffer, ulong byteOffset, Memory<T> data, CancellationToken cancellation)
        {
            var bytes = MemoryMarshal.AsBytes(data.Span);
            buffer.AsSpan((int)byteOffset, bytes.Length).CopyTo(bytes);
            return ValueTask.CompletedTask;
        }

        protected override void CopyCore(List<Action> commands, byte[] source, byte[] destination,
            ulong byteCount, ulong sourceByteOffset, ulong destinationByteOffset, BufferUsage destinationUsage)
        {
            Recorded++;
            commands.Add(() => source.AsSpan((int)sourceByteOffset, (int)byteCount)
                .CopyTo(destination.AsSpan((int)destinationByteOffset)));
        }

        protected override List<Action> BeginCore() => [];

        protected override void SubmitCore(List<Action> commands)
        {
            Submissions++;
            foreach (var command in commands) command();
        }

        protected override Task CompletionCore() => Completion;
        protected override void EndCore(List<Action> commands) => commands.Clear();
        protected override void DisposeCore() { }
        protected override byte[] CreateTextureCore(in TextureDesc desc) => new byte[desc.Width * desc.Height * 4];
        protected override void DestroyTextureCore(byte[] texture) { }
        protected override void DrawCore(List<Action> commands, DrawRange draw) => Recorded++;
        protected override void DispatchCore(List<Action> commands, Grid groups) => Recorded++;
    }
}
