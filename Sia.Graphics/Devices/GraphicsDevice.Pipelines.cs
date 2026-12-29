using Sia.Shader;
using Sia.Shader.Artifacts;
using Sia.Shader.Layout;

namespace Sia.Graphics;

public delegate void ComputeBinding<TCommands, TArgs>(TCommands commands, in TArgs args);
public delegate void RenderBinding<TCommands, TArgs>(TCommands commands, in RenderTarget target, in TArgs args);

public abstract partial class GraphicsDevice<TBuffer, TCommands, TTexture>
{
    private readonly Dictionary<int, IPipelineStorage> _pipelines = [];

    public virtual ShaderLimits ShaderLimits { get; } = new();
    protected virtual ShaderTarget Target => throw new NotSupportedException();
    protected virtual NativePipeline CreateComputeCore(ShaderArtifact shader) => throw new NotSupportedException();
    protected virtual NativePipeline CreateRenderCore(ShaderArtifact vertex, ShaderArtifact fragment, Format color)
        => throw new NotSupportedException();

    protected abstract class NativePipeline : IDisposable
    {
        /// <summary>Return any temporary native allocations that must outlive the submission.</summary>
        public abstract IDisposable? Bind(TCommands commands, ReadOnlySpan<BoundResource> resources, RenderTarget? target);
        public virtual void End(TCommands commands) { }
        public abstract void Dispose();
    }

    protected readonly record struct BoundResource(BindingInfo Info, Slice<BufferId, byte> Buffer,
        TextureView<TextureId> Texture, SamplerDesc Sampler, Memory<byte> Constants)
    {
        public bool ReadAliasesWrite { get; init; }
        public bool IsFrameTexture { get; init; }
    }

    public TextureDesc GetTextureDesc(TextureId id) => Resolve(id).Desc;
    public BufferDesc GetBufferDesc(BufferId id) => Resolve(id).Desc;

    public IPipelineOwner<ComputePipeline<TArgs>> CreateComputePipeline<TArgs>(in ComputeProgram<TArgs> program)
        where TArgs : struct, IBindings<BufferId, TextureId>
    {
        CheckIdle();
        var shader = Select<TArgs>(program.Shader, ShaderStage.Compute, TArgs.Layout);
        ShaderLimits.ValidateBindings(shader);
        var id = new PipelineId(Id, checked(++_nextSlot), 1);
        var pipeline = new ComputePipeline<TArgs>(id, shader.Layout.Id, shader.Entry.Workgroup!.Value);
        return RegisterNative(id, pipeline, shader, CreateComputeCore(shader));
    }

    public IPipelineOwner<RenderPipeline<TArgs>> CreateRenderPipeline<TArgs>(in RenderProgram<TArgs> program,
        in RenderPipelineDesc desc)
        where TArgs : struct, IBindings<BufferId, TextureId>
    {
        CheckIdle();
        var layout = TArgs.Layout;
        var vertex = Select<TArgs>(program.Vertex, ShaderStage.Vertex, layout);
        var fragment = Select<TArgs>(program.Fragment, ShaderStage.Fragment, layout);
        if (!Enum.IsDefined(desc.Color) || desc.Color == Format.Depth32Float)
            throw new ArgumentOutOfRangeException(nameof(desc));
        if (!vertex.Bindings.Span.SequenceEqual(fragment.Bindings.Span))
            throw new ArgumentException("Expected one linked vertex and fragment binding map.", nameof(program));
        ShaderLimits.ValidateBindings(vertex);
        var id = new PipelineId(Id, checked(++_nextSlot), 1);
        var pipeline = new RenderPipeline<TArgs>(id, vertex.Layout.Id, desc.Color);
        return RegisterNative(id, pipeline, vertex, CreateRenderCore(vertex, fragment, desc.Color));
    }

    private ShaderArtifact Select<TArgs>(ShaderSet set, ShaderStage stage, ShaderLayout layout)
        where TArgs : struct, IBindings<BufferId, TextureId>
    {
        ArgumentNullException.ThrowIfNull(set);
        if (set.Stage != stage || !set.Layout.Matches(layout))
            throw new ArgumentException($"Shader stage or layout does not match {typeof(TArgs).Name}.");
        return set.Get(Target);
    }

    private IPipelineOwner<T> RegisterNative<T>(PipelineId id, T pipeline, ShaderArtifact artifact, NativePipeline native)
        where T : struct
    {
        try {
            var owner = new PipelineOwner<T>(this, id, pipeline, artifact.Layout, artifact.Bindings, native);
            _pipelines.Add(id.Slot, owner);
            return owner;
        }
        catch {
            native.Dispose();
            throw;
        }
    }

    /// <summary>Bind native state before each dispatch. Native resources remain owned by the caller.</summary>
    public IPipelineOwner<ComputePipeline<TArgs>> BindCompute<TArgs>(WorkgroupSize group,
        ComputeBinding<TCommands, TArgs> bind, ComputeBinding<TCommands, TArgs>? end = null)
        where TArgs : struct, IBindings<BufferId, TextureId>
    {
        CheckIdle();
        ArgumentNullException.ThrowIfNull(bind);
        if (group.X == 0 || group.Y == 0 || group.Z == 0)
            throw new ArgumentOutOfRangeException(nameof(group));
        var id = new PipelineId(Id, checked(++_nextSlot), 1);
        var layout = TArgs.Layout;
        var pipeline = new ComputePipeline<TArgs>(id, layout.Id, group);
        return Register(id, pipeline, layout, bind, end);
    }

    /// <summary>Bind the native attachment and pipeline for one draw. End the pass in the matching callback.</summary>
    public IPipelineOwner<RenderPipeline<TArgs>> BindRender<TArgs>(Format color,
        RenderBinding<TCommands, TArgs> bind, RenderBinding<TCommands, TArgs>? end = null)
        where TArgs : struct, IBindings<BufferId, TextureId>
    {
        CheckIdle();
        ArgumentNullException.ThrowIfNull(bind);
        if (!Enum.IsDefined(color) || color == Format.Depth32Float)
            throw new ArgumentOutOfRangeException(nameof(color));
        var id = new PipelineId(Id, checked(++_nextSlot), 1);
        var layout = TArgs.Layout;
        var pipeline = new RenderPipeline<TArgs>(id, layout.Id, color);
        return Register(id, pipeline, layout, bind, end);
    }

    private IPipelineOwner<T> Register<T, TBind>(PipelineId id, T pipeline, ShaderLayout layout, TBind bind, TBind? end)
        where T : struct
        where TBind : Delegate
    {
        var owner = new PipelineOwner<T>(this, id, pipeline, layout, default, null, bind, end);
        _pipelines.Add(id.Slot, owner);
        return owner;
    }

    private interface IPipelineStorage
    {
        public void Release();
    }

    private sealed class PipelineOwner<T>(GraphicsDevice<TBuffer, TCommands, TTexture> device,
        PipelineId id, T pipeline, ShaderLayout layout, ReadOnlyMemory<PhysicalBinding> bindings, NativePipeline? native,
        Delegate? bind = null, Delegate? end = null) : IPipelineOwner<T>, IPipelineStorage
        where T : struct
    {
        public T Pipeline => pipeline;
        public Delegate? Bind => bind;
        public Delegate? End => end;
        public NativePipeline? Native => native;
        public ShaderLayout Layout => layout;
        public ReadOnlyMemory<PhysicalBinding> Bindings { get; } = bindings;
        // The device serializes recording. Native encoders copy all borrowed data before Bind returns.
        public BoundResource[] Resources { get; } = bindings.IsEmpty ? [] : new BoundResource[bindings.Length];

        public void Release() => native?.Dispose();

        public void Dispose()
        {
            if (device._disposed || !device._pipelines.ContainsKey(id.Slot)) return;
            device.CheckIdle();
            device._pipelines.Remove(id.Slot);
            if (native != null) device.Retire(Release);
        }
    }
}
