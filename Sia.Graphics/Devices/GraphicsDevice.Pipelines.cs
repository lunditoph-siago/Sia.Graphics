using Sia.Shader;
using Sia.Shader.Artifacts;
using Sia.Shader.Layout;

namespace Sia.Graphics;

public abstract partial class GraphicsDevice<TBuffer, TCommands, TTexture>
{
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
    }

    public TextureDesc GetTextureDesc(TextureId id) => Resolve(id).Desc;
    public BufferDesc GetBufferDesc(BufferId id) => Resolve(id).Desc;

    public IPipelineOwner<ComputePipeline<TArgs>> CreateComputePipeline<TArgs>(in ComputeProgram<TArgs> program)
        where TArgs : struct, IBindings<BufferId, TextureId>
    {
        CheckIdle();
        var shader = Select<TArgs>(program.Shader, ShaderStage.Compute);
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
        var vertex = Select<TArgs>(program.Vertex, ShaderStage.Vertex);
        var fragment = Select<TArgs>(program.Fragment, ShaderStage.Fragment);
        if (!Enum.IsDefined(desc.Color) || desc.Color == Format.Depth32Float)
            throw new ArgumentOutOfRangeException(nameof(desc));
        if (!vertex.Bindings.Span.SequenceEqual(fragment.Bindings.Span))
            throw new ArgumentException("Expected one linked vertex and fragment binding map.", nameof(program));
        ShaderLimits.ValidateBindings(vertex);
        var id = new PipelineId(Id, checked(++_nextSlot), 1);
        var pipeline = new RenderPipeline<TArgs>(id, vertex.Layout.Id, desc.Color);
        return RegisterNative(id, pipeline, vertex, CreateRenderCore(vertex, fragment, desc.Color));
    }

    private ShaderArtifact Select<TArgs>(ShaderSet set, ShaderStage stage)
        where TArgs : struct, IBindings<BufferId, TextureId>
    {
        ArgumentNullException.ThrowIfNull(set);
        if (set.Stage != stage || !set.Layout.Matches(TArgs.Layout))
            throw new ArgumentException($"Shader stage or layout does not match {typeof(TArgs).Name}.");
        return set.Get(Target);
    }

    private IPipelineOwner<T> RegisterNative<T>(PipelineId id, T pipeline, ShaderArtifact artifact, NativePipeline native)
        where T : struct
    {
        try {
            var owner = new PipelineOwner<T>(this, id, pipeline, artifact, native);
            _pipelines.Add(id.Slot, owner);
            return owner;
        }
        catch {
            native.Dispose();
            throw;
        }
    }
}
