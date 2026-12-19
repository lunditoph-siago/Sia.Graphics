using Sia;
using Sia.Graphics.Compute;
using Sia.Graphics.Reactive;
using Sia.Reactive;
using Sia.RenderGraph;
using Sia.UI;
using SiaReactive = Sia.Reactive.Reactive;

namespace Sia.WebGPU.Example;

internal sealed unsafe partial class CornellBoxApp
{
    private static readonly RenderGraphBufferKey s_AccumulationKey = new("accumulation");
    private static readonly RenderGraphTextureKey s_SurfaceKey = new("surface");
    private static readonly RenderGraphBufferKey s_UniformsKey = new("uniforms");
    private static readonly RenderGraphPassKey s_PresentPassKey = new("present");
    private static readonly RenderGraphPassKey s_UiPassKey = new("ui");

    private World? _renderGraphWorld;
    private WgpuRenderGraphRegistry? _renderGraph;
    private ReactiveMount<RenderGraphProps>? _renderGraphMount;

    private WgpuReactiveRenderGraphPassHandler? _presentPassHandler;
    private RenderGraphBufferHandle _pathUniforms;

    private void PreparePathTracer()
    {
        var graph = new ComputeGraph();
        var accumulation = graph.ImportBuffer(
            new("accumulation", _accumulationSize, RenderGraphBufferUsage.Storage));
        _pathUniforms = graph.ImportBuffer(
            new("uniforms", k_UniformSize, RenderGraphBufferUsage.Uniform));
        _pathDispatch = graph.Dispatch(_pathShader.Kernel, accumulation, _pathUniforms);
        graph.Export(accumulation, RenderGraphBufferUsage.Storage);

        var imports = new Dictionary<RenderGraphBufferHandle, WgpuHandle<WGPUBuffer>> {
            [accumulation] = _accumulation,
            [_pathUniforms] = _uniformBuffer,
        };
        _pathProgram = new(_device, _queue, graph.Compile(), [_pathShader], k_InFlight, imports);
    }

    private void DispatchPathTracer(ComputeBatch batch)
    {
        batch.Upload(_pathUniforms, GetUniforms());
        var group = _pathShader.WorkgroupSize;
        batch.SetWorkgroups(_pathDispatch,
            ((uint)_framebufferWidth + group.X - 1) / group.X,
            ((uint)_framebufferHeight + group.Y - 1) / group.Y);
    }

    private void InitializeRenderGraph()
    {
        _renderGraphWorld = new World();
        _renderGraph = _renderGraphWorld.ConfigureWgpuRenderGraph(_device, _queue);
        _presentPassHandler = ExecutePresentPass;
    }

    private void UpdateRenderGraph(WgpuHandle<WGPUTexture> surfaceTexture)
    {
        var props = new RenderGraphProps(
            this,
            _framebufferWidth,
            _framebufferHeight,
            _accumulation,
            surfaceTexture);

        if (_renderGraphMount is not { } mount) {
            _renderGraphMount = _renderGraphWorld!.Mount(RenderGraph, props);
            return;
        }
        if (mount.Props != props) {
            mount.Update(props);
        }
    }

    private static ReactiveNode RenderGraph(in RenderGraphProps props, ref Hooks hooks)
    {
        var registry = props.App._renderGraph!;

        hooks.UseImportedRenderGraphBuffer(registry, s_AccumulationKey,
            new("accumulation", props.App._accumulationSize, RenderGraphBufferUsage.Storage));
        hooks.UseImportedRenderGraphBufferBinding(registry, s_AccumulationKey, props.Accumulation);

        var surfaceDescriptor = new RenderGraphTextureDescriptor(
            "surface",
            (RenderGraphTextureFormat)(int)props.App._surfaceFormat,
            (uint)props.FramebufferWidth,
            (uint)props.FramebufferHeight,
            usage: RenderGraphTextureUsage.RenderAttachment);
        hooks.UseImportedRenderGraphTexture(registry, s_SurfaceKey, surfaceDescriptor);
        hooks.UseImportedRenderGraphTextureBinding(registry, s_SurfaceKey, props.SurfaceTexture);

        hooks.UseImportedRenderGraphBuffer(
            registry, s_UniformsKey,
            new RenderGraphBufferDescriptor("uniforms", k_UniformSize, RenderGraphBufferUsage.Uniform));
        hooks.UseImportedRenderGraphBufferBinding(registry, s_UniformsKey, props.App._uniformBuffer);

        hooks.UseRenderGraphPass(registry, s_PresentPassKey, "present", DeclarePresentPass);
        hooks.UseWgpuRenderGraphPassHandler(registry, s_PresentPassKey, props.App._presentPassHandler!);

        var windowSize = props.App.GetWindowSize();
        hooks.UseUiRenderPass(
            registry, props.App._uiWorld!, props.App._uiRenderer!,
            s_UiPassKey, s_SurfaceKey,
            new Size(windowSize.Width, windowSize.Height),
            WGPULoadOp.Load, outputCacheable: false);

        return SiaReactive.None;
    }

    private static void DeclarePresentPass(RenderGraphPassDeclarationBuilder pass) => pass
        .Read(s_UniformsKey, RenderGraphBufferUsage.Uniform)
        .Read(s_AccumulationKey, RenderGraphBufferUsage.Storage)
        .Write(s_SurfaceKey, RenderGraphTextureUsage.RenderAttachment);

    private void ExecutePresentPass(WgpuReactiveRenderGraphPassContext context)
    {
        var renderPass = context.GetOrBeginRenderPass(
            new WgpuReactiveRenderGraphColorAttachment(
                s_SurfaceKey, WGPULoadOp.Clear, ClearValue: new WGPUColor { A = 1.0 }, Cacheable: false));
        Wgpu.SetRenderPipeline(renderPass, _presentationPipeline);
        Wgpu.SetBindGroup(renderPass, 0, _presentationGroup);
        Wgpu.Draw(renderPass, 3);
    }

    private void DisposeRenderGraph()
    {
        if (_renderGraphMount is { } mount && mount.IsMounted) {
            mount.Unmount();
        }
        _renderGraphWorld?.Dispose();
        _renderGraphMount = null;
        _renderGraph = null;
        _renderGraphWorld = null;
    }

    private readonly record struct RenderGraphProps(
        CornellBoxApp App,
        int FramebufferWidth,
        int FramebufferHeight,
        WgpuHandle<WGPUBuffer> Accumulation,
        WgpuHandle<WGPUTexture> SurfaceTexture);
}
