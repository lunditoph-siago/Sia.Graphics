using System.Runtime.InteropServices;
using Usage = Sia.RenderGraph.RenderGraphBufferUsage;

namespace Sia.RenderGraph;

public sealed class ComputeGraph
{
    private readonly int _id = RenderGraphBuilder.NextGraphId();
    private readonly List<RenderGraphBufferDefinition> _buffers = [];
    private readonly List<RenderGraphCompiler.BufferHistory> _history = [];
    private readonly List<Node> _nodes = [];
    private readonly List<(Node[] Nodes, ComputePlan Plan)> _cache = [];
    private readonly int _capacity;
    private ComputePlan? _current;

    private sealed record Node(ComputeCommandKind Kind, ComputeKernel? Kernel,
        RenderGraphBufferUse[] Uses, HashSet<int> Dependencies, int Level);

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

    private RenderGraphBufferHandle AddBuffer(RenderGraphBufferDescriptor descriptor, bool imported)
    {
        RenderGraphValidation.Validate(descriptor);
        var handle = new RenderGraphBufferHandle(_id, _buffers.Count);
        _buffers.Add(new(descriptor, imported, false, Usage.None));
        _history.Add(new());
        Invalidate();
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
        foreach (ref readonly var history in CollectionsMarshal.AsSpan(_history))
            history.Reset();
        _current = null;
    }

    public int Clear(params ReadOnlySpan<ComputeBinding> destinations)
    {
        if (destinations.IsEmpty) throw new ArgumentException("Expected a destination.", nameof(destinations));
        var uses = new RenderGraphBufferUse[destinations.Length];
        for (var i = 0; i < destinations.Length; ++i)
            uses[i] = Use(destinations[i], RenderGraphAccess.Write, Usage.CopyDestination);
        return Append(ComputeCommandKind.Clear, null, uses);
    }

    public int Copy(ComputeBinding source, ComputeBinding destination)
    {
        var read = Use(source, RenderGraphAccess.Read, Usage.CopySource);
        var write = Use(destination, RenderGraphAccess.Write, Usage.CopyDestination);
        if (read.Range.Size != write.Range.Size || (read.BufferIndex == write.BufferIndex &&
            RenderGraphValidation.Overlaps(read.Range, write.Range)))
            throw new ArgumentException("Copy ranges must be equal in length and disjoint.");
        return Append(ComputeCommandKind.Copy, null, [read, write]);
    }

    public int Dispatch(ComputeKernel kernel, params ReadOnlySpan<ComputeBinding> bindings)
        => Record(kernel, bindings, null);

    public int DispatchIndirect(ComputeKernel kernel, RenderGraphBufferHandle arguments, ulong offset,
        params ReadOnlySpan<ComputeBinding> bindings)
    {
        if (offset % sizeof(uint) != 0) throw new ArgumentOutOfRangeException(nameof(offset));
        return Record(kernel, bindings, new ComputeBinding(arguments, new(offset, 3 * sizeof(uint))));
    }

    private int Record(ComputeKernel kernel, ReadOnlySpan<ComputeBinding> bindings, ComputeBinding? arguments)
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
            return Append(ComputeCommandKind.DispatchIndirect, kernel, uses);
        }
        return Append(ComputeCommandKind.Dispatch, kernel, uses);
    }

    private RenderGraphBufferDefinition GetBuffer(RenderGraphBufferHandle buffer)
    {
        if (buffer.GraphId != _id || (uint)buffer.Index >= (uint)_buffers.Count)
            throw new ArgumentException("Buffer belongs to another graph.", nameof(buffer));
        return _buffers[buffer.Index];
    }

    private RenderGraphBufferUse Use(ComputeBinding view, RenderGraphAccess access, Usage usage)
    {
        var buffer = GetBuffer(view.Buffer);
        var range = RenderGraphValidation.Normalize(buffer.Descriptor, view.Range);
        if (buffer.IsImported && (buffer.Descriptor.Usage & usage) != usage)
            throw new RenderGraphCompilationException($"'{buffer.Descriptor.Name}' lacks {usage} usage.");
        return new(view.Buffer.Index, access, usage, range);
    }

    private int Append(ComputeCommandKind kind, ComputeKernel? kernel, RenderGraphBufferUse[] uses)
    {
        var index = _nodes.Count;
        var name = kernel?.Name ?? kind.ToString();
        var history = CollectionsMarshal.AsSpan(_history);
        var buffers = CollectionsMarshal.AsSpan(_buffers);
        foreach (ref readonly var use in uses.AsSpan())
            history[use.BufferIndex].ValidateRead(buffers[use.BufferIndex], use, name);

        var dependencies = new HashSet<int>();
        foreach (ref readonly var use in uses.AsSpan())
            history[use.BufferIndex].Record(buffers[use.BufferIndex], use, index, dependencies);

        var level = 0;
        foreach (var dependency in dependencies)
            level = Math.Max(level, _nodes[dependency].Level + 1);
        _nodes.Add(new(kind, kernel, uses, dependencies, level));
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
            if (!Matches(entry.Nodes)) continue;
            _cache.RemoveAt(i);
            _cache.Add(entry);
            CacheHits++;
            return _current = entry.Plan;
        }

        var nodes = _nodes.ToArray();
        var passes = nodes.Select(n => new RenderGraphPassDefinition(
            n.Kernel?.Name ?? n.Kind.ToString(), RenderGraphPassKind.Compute, n.Uses, [], [], false)).ToArray();
        var definition = new RenderGraphDefinition(_id, [.. _buffers], [], passes) {
            PassGraphId = RenderGraphBuilder.NextGraphId()
        };
        var order = Enumerable.Range(0, nodes.Length)
            .OrderBy(i => nodes[i].Level)
            .ThenBy(i => nodes[i].Kind == ComputeCommandKind.Clear ? 0 : 1)
            .ThenBy(i => nodes[i].Kernel?.Name, StringComparer.Ordinal)
            .ToArray();
        var graph = RenderGraphCompiler.Compile(definition, nodes.Select(n => n.Dependencies).ToArray(), order);
        var commands = graph.Passes.Select(pass => {
            var node = nodes[pass.DeclarationIndex];
            return new ComputeCommand(node.Kind, node.Kernel, pass, node.Level);
        }).ToArray();
        var plan = new ComputePlan(graph, commands);
        if (_cache.Count == _capacity) _cache.RemoveAt(0);
        _cache.Add((nodes, plan));
        CacheMisses++;
        return _current = plan;
    }

    private bool Matches(Node[] previous)
    {
        if (previous.Length != _nodes.Count) return false;
        for (var i = 0; i < previous.Length; ++i) {
            var node = _nodes[i];
            if (node.Kind != previous[i].Kind || node.Kernel != previous[i].Kernel ||
                !node.Uses.AsSpan().SequenceEqual(previous[i].Uses)) return false;
        }
        return true;
    }
}
