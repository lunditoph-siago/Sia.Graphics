using System.Runtime.InteropServices;
using Usage = Sia.RenderGraph.RenderGraphBufferUsage;

namespace Sia.RenderGraph;

public sealed class ComputeGraph
{
    private readonly int _id = RenderGraphBuilder.NextGraphId();
    private readonly List<RenderGraphBufferDefinition> _buffers = [];
    private readonly List<RenderGraphCompiler.BufferHistory> _history = [];
    private readonly List<Node> _nodes = [];
    private readonly List<ComputePlan> _cache = [];
    private readonly int _capacity;
    private ComputePlan? _current;

    private readonly record struct Declaration(
        ComputeCommandKind Kind,
        ComputeKernel? Kernel,
        RenderGraphBufferUse[] Uses)
    {
        public bool Matches(in Declaration other) =>
            Kind == other.Kind && Kernel == other.Kernel && Uses.AsSpan().SequenceEqual(other.Uses);
    }

    private sealed record Node(
        Declaration Declaration,
        HashSet<int> Dependencies,
        HashSet<int>? Ordering,
        int Level);

    public ComputeGraph(int cacheCapacity = 8)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cacheCapacity);
        _capacity = cacheCapacity;
    }

    public int Count => _nodes.Count;
    public long CacheHits { get; private set; }
    public long CacheMisses { get; private set; }

    public RenderGraphBufferHandle ImportBuffer(RenderGraphBufferDescriptor descriptor)
        => AddBuffer(descriptor, true);

    public RenderGraphBufferHandle CreateBuffer(RenderGraphBufferDescriptor descriptor)
        => AddBuffer(descriptor, false);

    private RenderGraphBufferHandle AddBuffer(
        RenderGraphBufferDescriptor descriptor,
        bool imported,
        bool invalidate = true)
    {
        RenderGraphValidation.Validate(descriptor);
        var handle = new RenderGraphBufferHandle(_id, _buffers.Count);
        _buffers.Add(new(descriptor, imported, false, Usage.None));
        _history.Add(new());
        if (invalidate) Invalidate();
        return handle;
    }

    public void Export(RenderGraphBufferHandle buffer, Usage usage = Usage.None)
    {
        var definition = GetBuffer(buffer);
        RenderGraphValidation.Validate(usage, nameof(usage));
        if (definition.IsExported && (definition.ExportUsage & usage) == usage) return;
        _buffers[buffer.Index] = definition with { IsExported = true, ExportUsage = definition.ExportUsage | usage };
        Invalidate();
    }

    private void Invalidate()
    {
        _current = null;
        _cache.Clear();
    }

    public void Reset()
    {
        _nodes.Clear();
        foreach (ref var history in CollectionsMarshal.AsSpan(_history))
            history.Reset();
        _current = null;
    }

    internal readonly struct CoroutineRecording
    {
        private readonly ComputeGraph _graph;
        private readonly int _start;
        private readonly ComputePlan? _plan;
        private readonly RenderGraphBufferDefinition _previous;

        public ComputeBinding Frame { get; }

        public CoroutineRecording(
            ComputeGraph graph,
            RenderGraphBufferHandle frame,
            string entryPoint,
            uint size,
            ulong limit)
        {
            _graph = graph;
            _start = graph.Count;
            _plan = graph._current;
            if (!frame.IsValid) {
                frame = graph.AddBuffer(new($"{entryPoint}.frame", size, Usage.Storage), imported: false, invalidate: false);
            }
            else {
                _previous = graph.GetBuffer(frame);
                var descriptor = _previous.Descriptor;
                if (size > descriptor.Size) {
                    var capacity = Math.Max(size, Math.Min(limit, descriptor.Size * 2));
                    graph._buffers[frame.Index] = _previous with {
                        Descriptor = new(descriptor.Name, capacity, descriptor.Usage)
                    };
                }
            }
            Frame = new(frame, new(0, size));
        }

        public void Commit()
        {
            if (Frame.Range.Size > _previous.Descriptor.Size) _graph.Invalidate();
        }

        public void Rollback()
        {
            if (_previous.Descriptor.Size == 0) {
                _graph._buffers.RemoveAt(Frame.Buffer.Index);
                _graph._history.RemoveAt(Frame.Buffer.Index);
            }
            else {
                _graph._buffers[Frame.Buffer.Index] = _previous;
            }
            if (_graph.Count == _start) return;
            var prefix = _graph._nodes.GetRange(0, _start);
            _graph.Reset();
            foreach (var node in prefix)
                _graph.Append(node.Declaration);
            _graph._current = _plan;
        }
    }

    public int Clear(params ReadOnlySpan<ComputeBinding> destinations)
    {
        if (destinations.IsEmpty) throw new ArgumentException("Expected a destination.", nameof(destinations));
        var uses = new RenderGraphBufferUse[destinations.Length];
        for (var i = 0; i < destinations.Length; ++i)
            uses[i] = Use(destinations[i], RenderGraphAccess.Write, Usage.CopyDestination);
        return Append(new(ComputeCommandKind.Clear, null, uses));
    }

    public int Copy(ComputeBinding source, ComputeBinding destination)
    {
        var read = Use(source, RenderGraphAccess.Read, Usage.CopySource);
        var write = Use(destination, RenderGraphAccess.Write, Usage.CopyDestination);
        if (read.Range.Size != write.Range.Size || (read.BufferIndex == write.BufferIndex &&
            RenderGraphValidation.Overlaps(read.Range, write.Range)))
            throw new ArgumentException("Copy ranges must be equal in length and disjoint.");
        return Append(new(ComputeCommandKind.Copy, null, [read, write]));
    }

    public int Dispatch(ComputeKernel kernel, params ReadOnlySpan<ComputeBinding> bindings)
        => Record(kernel, arguments: null, bindings);

    public int DispatchIndirect(
        ComputeKernel kernel,
        RenderGraphBufferHandle arguments,
        ulong offset,
        params ReadOnlySpan<ComputeBinding> bindings)
    {
        if (offset % sizeof(uint) != 0) throw new ArgumentOutOfRangeException(nameof(offset));
        return Record(
            kernel,
            new ComputeBinding(arguments, new(offset, 3 * sizeof(uint))),
            bindings);
    }

    private int Record(
        ComputeKernel kernel,
        ComputeBinding? arguments,
        ReadOnlySpan<ComputeBinding> bindings)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        if (bindings.Length != kernel.Parameters.Count)
            throw new ArgumentException($"Wrong argument count for '{kernel.Name}'.", nameof(bindings));
        var uses = new RenderGraphBufferUse[bindings.Length + (arguments.HasValue ? 1 : 0)];
        for (var i = 0; i < bindings.Length; ++i) {
            var parameter = kernel.Parameters[i];
            uses[i] = Use(bindings[i], parameter.Access, parameter.Usage);
            if (kernel.Layout is { } layout) {
                ref readonly var slot = ref layout.GetBindings()[i];
                if (uses[i].Range.Size < (ulong)slot.Data!.ByteSize)
                    throw new ArgumentException($"Buffer at slot {slot.Slot.Index} is too small for '{kernel.Name}'.", nameof(bindings));
            }
        }
        if (arguments is { } indirect) {
            uses[^1] = Use(indirect, RenderGraphAccess.Read, Usage.Indirect);
            return Append(new(ComputeCommandKind.DispatchIndirect, kernel, uses));
        }
        return Append(new(ComputeCommandKind.Dispatch, kernel, uses));
    }

    private RenderGraphBufferDefinition GetBuffer(RenderGraphBufferHandle buffer)
    {
        if (buffer.GraphId != _id || (uint)buffer.Index >= (uint)_buffers.Count)
            throw new ArgumentException("Buffer belongs to another graph.", nameof(buffer));
        return _buffers[buffer.Index];
    }

    private RenderGraphBufferUse Use(
        ComputeBinding view,
        RenderGraphAccess access,
        Usage usage)
    {
        var buffer = GetBuffer(view.Buffer);
        var range = RenderGraphValidation.Normalize(buffer.Descriptor, view.Range);
        if (buffer.IsImported && (buffer.Descriptor.Usage & usage) != usage)
            throw new RenderGraphCompilationException($"'{buffer.Descriptor.Name}' lacks {usage} usage.");
        return new(view.Buffer.Index, access, usage, range);
    }

    private int Append(Declaration declaration)
    {
        var index = _nodes.Count;
        var (kind, kernel, uses) = declaration;
        var name = kernel?.Name ?? kind.ToString();
        var history = CollectionsMarshal.AsSpan(_history);
        var buffers = CollectionsMarshal.AsSpan(_buffers);
        foreach (ref readonly var use in uses.AsSpan())
            history[use.BufferIndex].ValidateRead(buffers[use.BufferIndex], use, name);

        var dependencies = new HashSet<int>();
        HashSet<int>? ordering = null;
        foreach (ref readonly var use in uses.AsSpan())
            history[use.BufferIndex].Record(buffers[use.BufferIndex], use, index, dependencies, ref ordering);

        var level = 0;
        foreach (var dependency in dependencies)
            level = Math.Max(level, _nodes[dependency].Level + 1);
        if (ordering != null) {
            foreach (var reader in ordering)
                level = Math.Max(level, _nodes[reader].Level + 1);
        }
        _nodes.Add(new(declaration, dependencies, ordering, level));
        _current = null;
        return index;
    }

    public ComputePlan Compile()
    {
        if (_current is not null) {
            CacheHits++;
            return _current;
        }
        for (var i = _cache.Count - 1; i >= 0; --i) {
            var entry = _cache[i];
            if (!entry.Recording.Matches(this)) continue;
            _cache.RemoveAt(i);
            _cache.Add(entry);
            CacheHits++;
            return _current = entry;
        }

        var passes = new RenderGraphPassDefinition[Count];
        var dependencies = new HashSet<int>[Count];
        HashSet<int>?[]? orderOnly = null;
        for (var i = 0; i < Count; i++) {
            var node = _nodes[i];
            var (kind, kernel, uses) = node.Declaration;
            passes[i] = new(kernel?.Name ?? kind.ToString(), RenderGraphPassKind.Compute, uses, [], [], false);
            dependencies[i] = node.Dependencies;
            if (node.Ordering is { } readers)
                (orderOnly ??= new HashSet<int>?[Count])[i] = readers;
        }
        var definition = new RenderGraphDefinition(_id, [.. _buffers], [], passes) {
            PassGraphId = RenderGraphBuilder.NextGraphId()
        };
        var order = Enumerable.Range(0, Count)
            .OrderBy(i => _nodes[i].Level)
            .ThenBy(i => _nodes[i].Declaration.Kind == ComputeCommandKind.Clear ? 0 : 1)
            .ThenBy(i => _nodes[i].Declaration.Kernel?.Name, StringComparer.Ordinal)
            .ToArray();
        var graph = RenderGraphCompiler.Compile(definition, dependencies, order, orderOnly);
        var commands = graph.Passes.Select(pass => {
            var node = _nodes[pass.DeclarationIndex];
            return new ComputeCommand(node.Declaration.Kind, node.Declaration.Kernel, pass, node.Level);
        }).ToArray();
        var plan = new ComputePlan(graph, commands, new(this, 0));
        if (_cache.Count == _capacity) _cache.RemoveAt(0);
        _cache.Add(plan);
        CacheMisses++;
        return _current = plan;
    }

    internal readonly struct CommandSnapshot
    {
        private readonly Declaration[] _entries;

        public int Count => _entries.Length;

        public CommandSnapshot(ComputeGraph graph, int first)
        {
            _entries = new Declaration[graph.Count - first];
            for (var i = 0; i < _entries.Length; ++i)
                _entries[i] = graph._nodes[first + i].Declaration;
        }

        public bool Matches(ComputeGraph graph)
        {
            if (Count != graph.Count) return false;
            for (var i = 0; i < Count; ++i)
                if (!_entries[i].Matches(graph._nodes[i].Declaration)) return false;
            return true;
        }

        public bool Matches(int first, CommandSnapshot stages)
        {
            for (var i = 0; i < stages.Count; ++i)
                if (!_entries[first + i].Matches(stages._entries[i])) return false;
            return true;
        }
    }
}
