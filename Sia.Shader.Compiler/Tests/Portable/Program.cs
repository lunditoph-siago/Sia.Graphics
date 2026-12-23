using Sia;
using Sia.Graphics.Reactive;
using Sia.Reactive;
using Sia.RenderGraph;
using System.Numerics;
using Sia.D3D12;
using Sia.Graphics;
using Sia.Vulkan;
using Sia.WebGPU;

foreach (var backend in args.Length == 0 ? new[] { "vulkan", "d3d12", "webgpu" } : args) {
    await using IGraphicsDevice device = backend switch {
        "vulkan" => VkGraphicsDevice.Create(),
        "d3d12" => Dx12GraphicsDevice.Create(),
        "webgpu" => await WgpuGraphicsDevice.CreateAsync(),
        _ => throw new ArgumentException(backend)
    };
    await RunAsync(device);
    Console.WriteLine($"{backend}: direct and reactive draw, sample, dispatch and readback passed");
}

static async Task RunAsync(IGraphicsDevice device)
{
    const int count = 131;
    const int size = count * sizeof(float);
    var input = Enumerable.Range(0, count).Select(i => (float)i).ToArray();
    using var source = device.CreateBuffer(new(size, BufferUsage.Storage | BufferUsage.CopyDst));
    using var output = device.CreateBuffer(new(size, BufferUsage.Storage | BufferUsage.CopySrc));
    using var staging = device.CreateBuffer(new(size, BufferUsage.CopyDst | BufferUsage.Readback));
    using var color = device.CreateTexture(new(8, 8, 1, 1, Format.Rgba8Unorm, TextureUsage.Attachment | TextureUsage.Sampled));
    var upload = device.Upload(source.Slice<float>(), input);
    Ticket done;
    using (var pipeline = device.CreateComputePipeline(Shaders.Transform))
    using (var sample = device.CreateComputePipeline(Shaders.Sample))
    using (var raster = device.CreateRenderPipeline(Shaders.Render, new(Format.Rgba8Unorm)))
    using (var batch = device.Queue.Begin()) {
        if (!batch.TryRender(out var render) || !batch.TryCompute(out var compute) || !batch.TryCopy(out var copy))
            throw new NotSupportedException("The test requires render, compute and copy commands.");
        var target = new RenderTarget(new(color.Id, new(Aspect.Color, 0, 1, 0, 1)),
            LoadOp.Clear, StoreOp.Store, Vector4.Zero);
        render.Draw(target, raster.Pipeline, new RenderArgs(), new(3, 1, 0, 0));
        compute.Dispatch(pipeline.Pipeline,
            new TransformArgs(source.Slice<float>(), output.Slice<float>(), count), invocations: count);
        compute.Dispatch(sample.Pipeline,
            new SampleArgs(target.Color, new(Filter.Nearest, AddressMode.Clamp, AddressMode.Clamp), output.Slice<float>(), count),
            invocations: count);
        copy.Copy(output.Slice<float>(), staging.Slice<float>());
        done = batch.Submit([upload]);
    }
    var result = new float[count];
    await device.ReadAsync(staging.Slice<float>(), result, done);
    Validate();

    using var world = new World();
    var graph = world.ConfigureRenderGraph(device);
    var mount = world.Mount(Declare, new Inputs(source, count));
    for (var frame = 0; frame < 2; frame++) {
        var ready = world.ExecuteRenderGraph();
        Array.Clear(result);
        await device.ReadAsync(graph.GetExportedBuffer<float>(new("staging")), result, ready);
        Validate();
    }
    mount.Unmount();
    world.PrepareRenderGraph();

    void Validate()
    {
        for (var i = 0; i < count; i++) {
            if (result[i] != input[i] * 2 + 2)
                throw new InvalidDataException($"Unexpected GPU result at index {i}: {result[i]}.");
        }
    }
}

static ReactiveNode Declare(in Inputs props, ref Hooks hooks)
{
    var graph = hooks.UseRenderGraph();
    var size = props.Count * sizeof(float);
    hooks.UseImportedRenderGraphBuffer(graph, new("source"), new("source", size, RenderGraphBufferUsage.Storage));
    hooks.UseImportedRenderGraphBufferBinding(graph, new("source"), props.Source);
    hooks.UseRenderGraphBuffer(graph, new("out"), new("out", size));
    hooks.UseRenderGraphBuffer(graph, new("staging"), new("staging", size));
    hooks.UseRenderGraphBufferExport(graph, new("staging"), RenderGraphBufferUsage.MapRead);
    hooks.UseRenderGraphTexture(graph, new("color"), new("color", RenderGraphTextureFormat.RGBA8Unorm, 8, 8));
    hooks.UseRenderPass(graph, new("draw"), Shaders.Render, new RenderGraphArgs(), new("color"), new(3, 1, 0, 0));
    hooks.UseComputePass(graph, new("transform"), Shaders.Transform,
        new TransformGraphArgs(new("source"), new("out"), props.Count), invocations: props.Count);
    hooks.UseComputePass(graph, new("sample"), Shaders.Sample,
        new SampleGraphArgs(new("color"), new(Filter.Nearest, AddressMode.Clamp, AddressMode.Clamp), new("out"), props.Count),
        invocations: props.Count);
    hooks.UseRenderGraphPass(graph, new("copy"), "copy", static p =>
        p.Read(new RenderGraphBufferKey("out"), RenderGraphBufferUsage.CopySource)
            .Write(new RenderGraphBufferKey("staging"), RenderGraphBufferUsage.CopyDestination));
    hooks.UseRenderGraphPassHandler(graph, new("copy"), size,
        static (length, p) => p.Copy(new("out"), new("staging"), length));
    return Reactive.None;
}

internal readonly record struct Inputs(IBufferOwner Source, uint Count);
