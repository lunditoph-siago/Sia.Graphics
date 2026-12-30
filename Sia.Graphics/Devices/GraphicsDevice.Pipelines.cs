using Sia.Shader;
using Sia.Shader.Artifacts;
using Sia.Shader.Layout;

namespace Sia.Graphics;

public delegate void ComputeBinding<TCommands, TArgs>(TCommands commands, in TArgs args);
public delegate void RenderBinding<TCommands, TArgs>(
    TCommands commands,
    in RenderTarget target,
    in TArgs args);

public abstract partial class GraphicsDevice<TBuffer, TCommands, TTexture>
{
    private readonly HashSet<Pipeline> _pipelines = new(ReferenceEqualityComparer.Instance);

    public virtual ShaderLimits ShaderLimits { get; } = new();
    protected virtual ShaderTarget Target => throw new NotSupportedException();
    protected virtual NativePipeline CreateNativeComputePipeline(ShaderArtifact shader)
        => throw new NotSupportedException();
    protected virtual NativePipeline CreateNativeRenderPipeline(
        ShaderArtifact vertex,
        ShaderArtifact fragment,
        Format color)
        => throw new NotSupportedException();

    protected abstract class NativePipeline : IDisposable
    {
        public abstract IDisposable? Bind(
            TCommands commands,
            ReadOnlySpan<BoundResource> resources,
            RenderTarget? target);
        public virtual void End(TCommands commands) { }
        public abstract void Dispose();
    }

    protected readonly record struct BoundResource(
        BindingInfo Info,
        Slice<BufferId, byte> Buffer = default,
        TextureView<TextureId> Texture = default,
        SamplerDesc Sampler = default,
        Memory<byte> Constants = default)
    {
        public bool ReadAliasesWrite { get; init; }
        public bool IsFrameTexture { get; init; }
    }

    public TextureDesc GetTextureDesc(TextureId id) => Resolve(id).Desc;
    public BufferDesc GetBufferDesc(BufferId id) => Resolve(id).Desc;

    public IComputePipeline<TArgs> CreateComputePipeline<TArgs>(
        in ComputeProgram<TArgs> program)
        where TArgs : struct, IBindings<BufferId, TextureId>
    {
        CheckIdle();
        var shader = Select<TArgs>(program.Shader, ShaderStage.Compute, TArgs.Layout);
        ShaderLimits.ValidateBindings(shader);
        var native = CreateNativeComputePipeline(shader);
        try {
            return Track(new ComputeEntry<TArgs>(
                this,
                shader.Entry.Workgroup!.Value,
                shader.Layout,
                shader.Bindings,
                native));
        }
        catch {
            native.Dispose();
            throw;
        }
    }

    public IRenderPipeline<TArgs> CreateRenderPipeline<TArgs>(
        in RenderProgram<TArgs> program,
        Format color)
        where TArgs : struct, IBindings<BufferId, TextureId>
    {
        CheckIdle();
        var layout = TArgs.Layout;
        var vertex = Select<TArgs>(program.Vertex, ShaderStage.Vertex, layout);
        var fragment = Select<TArgs>(program.Fragment, ShaderStage.Fragment, layout);
        if (!Enum.IsDefined(color) || color == Format.Depth32Float)
            throw new ArgumentOutOfRangeException(nameof(color));
        if (!vertex.Bindings.Span.SequenceEqual(fragment.Bindings.Span))
            throw new ArgumentException("Expected one linked vertex and fragment binding map.", nameof(program));
        ShaderLimits.ValidateBindings(vertex);
        var native = CreateNativeRenderPipeline(vertex, fragment, color);
        try {
            return Track(new RenderEntry<TArgs>(this, color, vertex.Layout, vertex.Bindings, native));
        }
        catch {
            native.Dispose();
            throw;
        }
    }

    private ShaderArtifact Select<TArgs>(ShaderSet set, ShaderStage stage, ShaderLayout layout)
        where TArgs : struct, IBindings<BufferId, TextureId>
    {
        ArgumentNullException.ThrowIfNull(set);
        if (set.Stage != stage || !set.Layout.Matches(layout))
            throw new ArgumentException($"Shader stage or layout does not match {typeof(TArgs).Name}.");
        return set.Get(Target);
    }

    public IComputePipeline<TArgs> BindCompute<TArgs>(
        WorkgroupSize group,
        ComputeBinding<TCommands, TArgs> bind,
        ComputeBinding<TCommands, TArgs>? end = null)
        where TArgs : struct, IBindings<BufferId, TextureId>
    {
        CheckIdle();
        ArgumentNullException.ThrowIfNull(bind);
        if (group.X == 0 || group.Y == 0 || group.Z == 0)
            throw new ArgumentOutOfRangeException(nameof(group));
        return Track(new ComputeEntry<TArgs>(this, group, TArgs.Layout, bind: bind, end: end));
    }

    public IRenderPipeline<TArgs> BindRender<TArgs>(
        Format color,
        RenderBinding<TCommands, TArgs> bind,
        RenderBinding<TCommands, TArgs>? end = null)
        where TArgs : struct, IBindings<BufferId, TextureId>
    {
        CheckIdle();
        ArgumentNullException.ThrowIfNull(bind);
        if (!Enum.IsDefined(color) || color == Format.Depth32Float)
            throw new ArgumentOutOfRangeException(nameof(color));
        return Track(new RenderEntry<TArgs>(this, color, TArgs.Layout, bind: bind, end: end));
    }

    private T Track<T>(T pipeline) where T : Pipeline
    {
        _pipelines.Add(pipeline);
        return pipeline;
    }

    private abstract class Pipeline(
        GraphicsDevice<TBuffer, TCommands, TTexture> device,
        ShaderLayout layout,
        ReadOnlyMemory<PhysicalBinding> bindings,
        NativePipeline? native) : IDisposable
    {
        public GraphicsDevice<TBuffer, TCommands, TTexture>? Device { get; private set; } = device;
        public NativePipeline? Native { get; private set; } = native;
        public ShaderLayout Layout => layout;
        public ReadOnlyMemory<PhysicalBinding> Bindings { get; } = bindings;
        public BoundResource[] Resources { get; private set; } = bindings.IsEmpty ? [] : new BoundResource[bindings.Length];

        public void Dispose()
        {
            if (Device is not { } owner || owner._disposed) return;
            owner.CheckIdle();
            owner._pipelines.Remove(this);
            Device = null;
            if (Native == null) Release();
            else owner.Retire(Release);
        }

        public virtual void Release()
        {
            Device = null;
            Resources = [];
            var native = Native;
            Native = null;
            native?.Dispose();
        }
    }

    private sealed class ComputeEntry<TArgs>(
        GraphicsDevice<TBuffer, TCommands, TTexture> device,
        WorkgroupSize workgroup,
        ShaderLayout layout,
        ReadOnlyMemory<PhysicalBinding> bindings = default,
        NativePipeline? native = null,
        ComputeBinding<TCommands, TArgs>? bind = null,
        ComputeBinding<TCommands, TArgs>? end = null)
        : Pipeline(device, layout, bindings, native), IComputePipeline<TArgs>
        where TArgs : struct, IBindings<BufferId, TextureId>
    {
        public WorkgroupSize Workgroup => workgroup;
        public ComputeBinding<TCommands, TArgs>? Bind { get; private set; } = bind;
        public ComputeBinding<TCommands, TArgs>? End { get; private set; } = end;

        public override void Release()
        {
            Bind = End = null;
            base.Release();
        }
    }

    private sealed class RenderEntry<TArgs>(
        GraphicsDevice<TBuffer, TCommands, TTexture> device,
        Format color,
        ShaderLayout layout,
        ReadOnlyMemory<PhysicalBinding> bindings = default,
        NativePipeline? native = null,
        RenderBinding<TCommands, TArgs>? bind = null,
        RenderBinding<TCommands, TArgs>? end = null)
        : Pipeline(device, layout, bindings, native), IRenderPipeline<TArgs>
        where TArgs : struct, IBindings<BufferId, TextureId>
    {
        public Format Color => color;
        public RenderBinding<TCommands, TArgs>? Bind { get; private set; } = bind;
        public RenderBinding<TCommands, TArgs>? End { get; private set; } = end;

        public override void Release()
        {
            Bind = End = null;
            base.Release();
        }
    }
}
