using Sia.Shader.Compiler.Translation;
using Sia.Shader.Compiler.Translation.Analysis;
using Sia.Shader.Compiler.Translation.IR;
using Sia.Shader.Compiler.Wgsl;

namespace Sia.Shader.Compiler;

internal readonly record struct WavefrontEntryRange(uint Capacity, uint MaxOffset);

public sealed class ComputeWavefrontCompilation
{
    private readonly Lazy<string[]> _sources;
    private readonly int _tokens;
    private readonly uint _privateWords;
    private readonly uint _liveWord;
    private readonly bool _compactEntry;
    private readonly WavefrontEntryRange _entryRange;
    private readonly ShaderTarget _target;

    private bool Packed => _privateWords == 3 && _liveWord != 0;
    private int Buckets => _privateWords == 0 ? _tokens : 1;
    public uint HeaderSize => checked((uint)(7 + 3 * Buckets) * sizeof(uint));
    public uint ArgumentSize => checked((uint)(4 + 3 * Buckets) * sizeof(uint));
    public string Prepare { get; }
    public string? Gather { get; }
    public int MaxStepsPerRound => _privateWords == 0 ? 1 : 128;
    public int PipelineCount => Buckets + 1;

    internal ComputeWavefrontCompilation(IReadOnlyList<ComputeShaderCompilation> stages, Module[] modules,
        ShaderTarget target, uint privateWords, bool fused, uint liveWord, uint frameStride, WavefrontEntryRange entryRange)
    {
        _tokens = stages.Count - 1;
        _target = target;
        _privateWords = privateWords;
        _liveWord = fused && privateWords <= 16 ? liveWord : 0;
        if (fused && _liveWord != 0 && stages[0].Bindings is [{ Space: AddressSpace.Storage } first, _] &&
            (first.Access & StorageAccess.Write) != 0 && stages[1].Bindings is [var output, _] && first.Binding == output.Binding)
            _entryRange = entryRange;
        _compactEntry = _entryRange.Capacity != 0 && Packed && frameStride >= 4 * sizeof(uint);
        _sources = new(() => Compile(stages, modules, fused));
        Prepare = EmitPrepare();
        if (Buckets > 2) Gather = EmitGather();
    }

    public string GetStage(int index)
    {
        if ((uint)index > _tokens) throw new ArgumentOutOfRangeException(nameof(index));
        return _sources.Value[_privateWords == 0 || index == 0 ? index : 1];
    }

    private string[] Compile(IReadOnlyList<ComputeShaderCompilation> stages, Module[] inputs, bool fused)
    {
        var limits = _target.ResourceLimits;
        var backend = WgslBackend.Instance;
        var modules = new Module[fused ? PipelineCount : stages.Count];
        for (var i = 0; i < modules.Length; i++) {
            var stage = stages[i];
            if (stage.Bindings.Count(b => b.Space == AddressSpace.Storage) >= limits.GetStorageBufferLimit(ShaderStage.Compute))
                throw new NotSupportedException("The wavefront queue exceeds the target storage buffer count.");
            backend.ValidateInput(inputs[i], _target);
            if (i != 0 && ShaderEffectAnalysis.Compute(inputs[i]).Values.Any(e => (e & ShaderEffects.Convergent) != 0))
                throw new NotSupportedException("A compacted continuation cannot synchronize its original workgroup.");
            modules[i] = backend.Prepare(CanonicalShaderPipeline.Prepare(inputs[i]), _target);
            backend.ValidatePrepared(modules[i], _target);
        }
        var sources = new string[PipelineCount];
        for (var i = 0; i < sources.Length; i++) {
            sources[i] = EmitStage(modules, stages[i], i, fused && i > 0);
            backend.ValidateArtifact(sources[i], _target);
        }
        return sources;
    }

    internal Artifacts.WavefrontArtifact Export() =>
        new(Prepare, Gather, Enumerable.Range(0, PipelineCount).Select(GetStage).ToArray(),
            MaxStepsPerRound, HeaderSize, ArgumentSize, _target.ResourceLimits.MaxStorageBufferBindingSize);

    public uint GetQueueSize(uint capacity)
    {
        var size = checked(HeaderSize + capacity * (Gather is null ? 2u : 3u) * sizeof(uint));
        if (size > _target.ResourceLimits.MaxStorageBufferBindingSize)
            throw new ArgumentOutOfRangeException(nameof(capacity), "The wavefront queue exceeds the storage buffer limit.");
        return size;
    }

    private string Queue(uint binding) => $$"""
        struct SiaWavefront {
            capacity: u32,
            groupsX: u32,
            groupsY: u32,
            groupsZ: u32,
            activeCount: u32,
            scanCount: u32,
            bank: u32,
            pending: array<atomic<u32>, {{Buckets}}>,
            lengths: array<u32, {{Buckets}}>,
            offsets: array<u32, {{Buckets}}>,
            items: array<u32>,
        }
        @group(0) @binding({{binding}}) var<storage, read_write> sia_queue: SiaWavefront;

        """;

    private string EmitPrepare()
    {
        var dense = _entryRange.Capacity == 0 ? "total >= capacity - capacity / 4u"
            : "total == capacity || (sia_queue.lengths[0] == capacity && total >= capacity - capacity / 4u)";
        var counts = _privateWords != 0 ? $$"""
            let total = atomicExchange(&sia_queue.pending[0], 0u);
            let capacity = sia_queue.capacity;
            let span = select(total, capacity, {{dense}});
            sia_queue.lengths[0] = span;
            dispatch_args(4u, span);
            """ : $$"""
            var total = 0u;
            for (var t = 0u; t < {{Buckets}}u; t++) {
                let n = atomicExchange(&sia_queue.pending[t], 0u);
                sia_queue.lengths[t] = n;
                sia_queue.offsets[t] = total;
                total += n;
                dispatch_args(4u + 3u * t, n);
            }
            """;
        return Queue(0) + $$"""
            @group(0) @binding(1) var<storage, read_write> sia_args: array<u32>;

            fn dispatch_args(slot: u32, count: u32) {
                let groups = (count + 127u) / 128u;
                sia_args[slot] = min(65535u, groups);
                sia_args[slot + 1u] = max(1u, (groups + 65534u) / 65535u);
                sia_args[slot + 2u] = 1u;
            }

            @compute @workgroup_size(1)
            fn prepare() {
                {{counts}}
                sia_queue.scanCount = sia_queue.activeCount;
                sia_queue.activeCount = total;
                sia_args[0] = total;
                {{(Buckets <= 2 ? "sia_queue.bank = sia_queue.capacity - sia_queue.bank;" :
                    "dispatch_args(1u, select(0u, sia_queue.scanCount, total > 0u));")}}
            }
            """;
    }

    private string EmitGather() => Queue(0) + """
        @group(0) @binding(1) var<storage, read> sia_tokens: array<u32>;

        @compute @workgroup_size(128)
        fn gather(@builtin(global_invocation_id) gid: vec3<u32>) {
            let pos = gid.x + gid.y * 65535u * 128u;
            if (pos >= sia_queue.scanCount) { return; }
            let n = sia_queue.capacity;
            let rank = sia_queue.items[2u * n + pos];
            if (rank == 0xffffffffu) { return; }
            let id = sia_queue.items[n + pos];
            let bucket = sia_tokens[id] - 1u;
            sia_queue.items[sia_queue.offsets[bucket] + rank] = id;
        }
        """;

    private static string? EntryBuffer(Module entry, Module resume)
    {
        if (resume.Constants.Count != 0 || resume.Functions.Count != 1 ||
            entry.Globals.Where(g => g.Space == AddressSpace.Storage).ToArray() is not [var buffer] ||
            buffer.Type is not ShaderType.Structure { Members: [{ Name: "data", Type: ShaderType.Array { Length: null } }] } ||
            !resume.Globals.Any(g => g.Name == "sia_budget" && g.Space == AddressSpace.Private && g.Type == ShaderType.U32))
            return null;
        foreach (var type in resume.Structures)
            if (!entry.Structures.Any(t => t.Name == type.Name && t.Members.SequenceEqual(type.Members))) return null;
        foreach (var global in resume.Globals) {
            if (global.Name == "sia_budget") continue;
            if (!entry.Globals.Any(g => g.Name == global.Name && g.Binding == global.Binding && g.Space == global.Space &&
                g.Type is ShaderType.Structure a && global.Type is ShaderType.Structure b && a.Name == b.Name)) return null;
        }
        return buffer.Name;
    }

    private string EmitFirstSlice(string buffer, string frame, uint width, string invoke)
    {
        return $$"""
            let live = {{frame}}.data[0] - 1u < {{_tokens}}u;
            let heavy = {{frame}}.data[{{_liveWord}}u] > {{WavefrontCountdown.ShortBudget}}u;
            let safe = live && extent.x == capacity && capacity <= {{_entryRange.Capacity}}u &&
                capacity + {{_entryRange.MaxOffset}}u <= arrayLength(&{{buffer}}.data);
            if (live && heavy) { atomicAdd(&sia_long, 1u); }
            if (safe && !heavy) {
                sia_budget = {{WavefrontCountdown.ShortBudget}}u;
                {{invoke}}
            }
            workgroupBarrier();
            if (safe && heavy && atomicLoad(&sia_long) >= {{width - width / 4}}u) {
                sia_budget = {{MaxStepsPerRound}}u;
                {{invoke}}
            }
            """;
    }

    private string CopyFrame(string frame, bool restore)
    {
        string Copy(string field, string plane)
        {
            var local = $"{frame}.data[{field}]";
            var storage = $"sia_frames[{plane} * capacity + id]";
            return restore ? $"{local} = {storage};" : $"{storage} = {local};";
        }
        if (_privateWords > 16)
            return $"for (var i = 1u; i < {_privateWords}u; i++) {{ {Copy("i", "i")} }}";
        return string.Join("\n", Enumerable.Range(1, (int)_privateWords - 1)
            .Where(i => i != _liveWord).Select((i, j) => Copy($"{i}u", $"{j + 1}u")));
    }

    private string EmitStage(Module[] modules, ComputeShaderCompilation stage, int index, bool fused)
    {
        var module = modules[index];
        var entry = module.Functions.Single(f => f.Stage == ShaderStage.Compute);
        var localFrame = _privateWords != 0;
        var batch = index > 0 && localFrame;
        var buffer = index == 0 && _entryRange.Capacity != 0 ? EntryBuffer(module, modules[1]) : null;
        var start = buffer is not null;
        var entries = batch && !fused ? modules.Skip(1).Select(m => m.Functions.Single()).ToArray() : [entry];
        var functions = module.Functions.Where(f => f != entry).ToList();
        void AddFunction(ShaderFunction source, bool expand)
        {
            var function = new ShaderFunction(source.Name) { Body = expand ? WavefrontCountdown.Expand(source.Body, start) : source.Body };
            function.Arguments.AddRange(source.Arguments.Select(a => a with { Binding = null }));
            functions.Add(function);
        }
        foreach (var source in entries) AddFunction(source, fused);
        if (start) AddFunction(modules[1].Functions.Single(), true);
        var combined = module.WithFunctions(functions);
        if (start) {
            combined.Globals.Add(modules[1].Globals.Single(g => g.Name == "sia_budget"));
            combined.Enables.UnionWith(modules[1].Enables);
        }
        var body = WgslWriter.Emit(combined);
        var element = Packed ? "vec2<u32>" : "u32";
        var binding = stage.Bindings[^1].Binding;
        var frame = module.Globals.Single(g => localFrame ? g.Name == "sia_frame" : g.Binding?.Binding == binding).Name;
        if (localFrame)
            body += $"@group(0) @binding({binding}) var<storage, read_write> sia_frames: array<{element}>;\n";
        if (start) body += "var<workgroup> sia_long: atomic<u32>;\n";
        var local = stage.WorkgroupSize;
        var size = $"vec3<u32>({local.X}u, {local.Y}u, {local.Z}u)";
        string Argument(FunctionArgument a) => a.Binding?.Builtin switch {
            "global_invocation_id" => "logical",
            "local_invocation_id" => $"logical % {size}",
            "workgroup_id" => $"logical / {size}",
            "num_workgroups" => "domain",
            _ => throw new NotSupportedException($"Unsupported wavefront builtin '{a.Binding?.Builtin}'.")
        };
        string Invoke(ShaderFunction f) => $"{f.Name}({string.Join(", ", f.Arguments.Select(Argument))});";
        var state = $"{frame}.data[{_liveWord}u]";
        if (_liveWord != 0 && !start) state = $"select(0u, {state}, token < {_tokens}u)";
        var payload = Packed ? $"{frame}.data[{3 - _liveWord}u]" : "";
        var destination = start && _compactEntry ? "capacity + rank" : "id";
        var save = Packed ? $"sia_frames[{destination}] = vec2<u32>({state}, {payload});"
            : start ? $"sia_frames[id] = {state};\n{CopyFrame(frame, false)}" : localFrame ? $$"""
            sia_frames[id] = {{state}};
            if (token < {{_tokens}}u) {
                {{CopyFrame(frame, false)}}
            }
            """ : "";
        var advance = fused ? $$"""
            sia_budget = budget;
            {{Invoke(entry)}}
            token = {{frame}}.data[0] - 1u;
            """ : $$"""
            for (var step = 0u; step < budget && token < {{_tokens}}u; step++) {
                {{(entries.Length == 1 ? Invoke(entries[0]) : $"if (token == 0u) {{ {Invoke(entries[0])} }} else {{ {Invoke(entries[1])} }}")}}
                token = {{frame}}.data[0] - 1u;
            }
            """;
        var restore = Packed ? $$"""
            let payload = sia_frames[{{(_compactEntry ? "select(id, capacity + lane, first)" : "id")}}];
            let state = payload.x;
            """ : "let state = sia_frames[id];";
        var resume = batch ? $$"""
            {{restore}}
            if ({{(_liveWord == 0 ? $"state - 1u < {_tokens}u" : "state != 0u")}}) {
                {{(_liveWord == 0 ? "token = state - 1u;" : "")}}
                {{frame}}.data[{{_liveWord}}u] = state;
                {{(Packed ? $"{payload} = payload.y;" : CopyFrame(frame, true))}}
                let steps = select(16u, {{MaxStepsPerRound}}u,
                    sia_queue.activeCount == capacity || sia_queue.activeCount <= capacity / 4u);
                let budget = select(1u, steps, extent.x == capacity);
                {{advance}}
                {{save}}
            }
            """ : $"{Invoke(entry)}\ntoken = {frame}.data[id] - 1u;";
        var groups = index == 0 ? ", @builtin(num_workgroups) groups: vec3<u32>" : "";
        var groupSize = index == 0 ? $"{local.X}, {local.Y}, {local.Z}" : "128";
        var prefix = buffer is null ? "" : EmitFirstSlice(buffer, frame, local.X * local.Y * local.Z,
            Invoke(modules[1].Functions.Single()));
        var init = index == 0 ? $$"""
            let domain = groups;
            let extent = domain * {{size}};
            let capacity = extent.x * extent.y * extent.z;
            let logical = gid;
            let id = gid.x + extent.x * (gid.y + extent.y * gid.z);
            let pos = id;
            let valid = true;
            if (id == 0u) {
                sia_queue.capacity = capacity;
                sia_queue.groupsX = groups.x;
                sia_queue.groupsY = groups.y;
                sia_queue.groupsZ = groups.z;
                sia_queue.activeCount = {{(start && _compactEntry ? "0u" : "capacity")}};
            }
            {{Invoke(entry)}}
            {{prefix}}
            let token = {{frame}}.data[{{(localFrame ? "0" : "id")}}] - 1u;
            {{(start ? "" : save)}}
            """ : $$"""
            let domain = vec3<u32>(sia_queue.groupsX, sia_queue.groupsY, sia_queue.groupsZ);
            let extent = domain * {{size}};
            let capacity = sia_queue.capacity;
            let lane = gid.x + gid.y * 65535u * 128u;
            let valid = lane < sia_queue.lengths[{{index - 1}}];
            let pos = sia_queue.offsets[{{index - 1}}] + lane;
            var id = 0u;
            var token = 0xffffffffu;
            if (valid) {
                {{(batch ? $$"""
                id = lane;
                {{(_compactEntry ? "let first = sia_queue.scanCount == 0u;" : "")}}
                if ({{(_compactEntry ? "first || " : "")}}sia_queue.lengths[0] != capacity) {
                    id = sia_queue.items[sia_queue.bank + lane];
                }
                """ : $"id = sia_queue.items[{InputIndex(index)}];")}}
                var logical = vec3<u32>(id, 0u, 0u);
                if (extent.x != capacity) {
                    let row = id / extent.x;
                    logical = vec3<u32>(id % extent.x, row % extent.y, row / extent.y);
                }
                {{resume}}
            }
            """;
        if (start) return body + Queue(binding + 1) + $$"""
            @compute @workgroup_size({{groupSize}})
            fn sia_wavefront(@builtin(global_invocation_id) gid: vec3<u32>{{groups}}) {
                {{init}}
                if (token < {{_tokens}}u) {
                    let rank = atomicAdd(&sia_queue.pending[0], 1u);
                    {{save}}
                    sia_queue.items[capacity + rank] = id;
                }
            }
            """;
        if (Buckets == 1) return body + Queue(binding + 1) + $$"""
            var<workgroup> sia_count: atomic<u32>;
            var<workgroup> sia_base: u32;

            @compute @workgroup_size({{groupSize}})
            fn sia_wavefront(@builtin(global_invocation_id) gid: vec3<u32>{{groups}}, @builtin(local_invocation_index) local: u32) {
                {{init}}
                let alive = token < {{_tokens}}u;
                var rank = 0u;
                if (alive) {
                    rank = atomicAdd(&sia_count, 1u);
                }
                workgroupBarrier();
                if (local == 0u) {
                    let count = atomicLoad(&sia_count);
                    if (count > 0u) {
                        sia_base = atomicAdd(&sia_queue.pending[0], count);
                    }
                }
                workgroupBarrier();
                if (alive) {
                    sia_queue.items[capacity - sia_queue.bank + sia_base + rank] = id;
                }
            }
            """;
        var scatter = Buckets == 2 ? """
            if (alive) {
                let dst = select(rank, capacity - 1u - rank, token == 1u);
                sia_queue.items[capacity - sia_queue.bank + dst] = id;
            }
            """ : """
            if (valid) {
                sia_queue.items[capacity + pos] = id;
                sia_queue.items[2u * capacity + pos] = rank;
            }
            """;
        return body + Queue(binding + 1) + $$"""
            var<workgroup> sia_histogram: array<atomic<u32>, {{Buckets}}>;

            @compute @workgroup_size({{groupSize}})
            fn sia_wavefront(@builtin(global_invocation_id) gid: vec3<u32>{{groups}}) {
                {{init}}
                let alive = token < {{_tokens}}u;
                let bucket = token;
                var rank = 0xffffffffu;
                if (alive) {
                    rank = atomicAdd(&sia_histogram[bucket], 1u);
                }
                workgroupBarrier();
                if (rank == 0u) {
                    let count = atomicLoad(&sia_histogram[bucket]);
                    let base = atomicAdd(&sia_queue.pending[bucket], count);
                    atomicStore(&sia_histogram[bucket], base);
                }
                workgroupBarrier();
                if (alive) {
                    rank += atomicLoad(&sia_histogram[bucket]);
                }
                {{scatter}}
            }
            """;
    }

    private string InputIndex(int index)
    {
        if (Buckets > 2) return "pos";
        return index == 1 ? "sia_queue.bank + lane" : "sia_queue.bank + capacity - 1u - lane";
    }
}
