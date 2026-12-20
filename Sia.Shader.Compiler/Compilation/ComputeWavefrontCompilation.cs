using Sia.Shader.Compiler.Translation;
using Sia.Shader.Compiler.Translation.IR;
using Sia.Shader.Compiler.Wgsl;

namespace Sia.Shader.Compiler;

public sealed class ComputeWavefrontCompilation
{
    private readonly Lazy<string[]> _sources;
    private readonly int _tokens;
    private readonly uint _privateWords;
    private readonly ShaderTarget _target;

    public uint HeaderSize => checked((uint)(7 + 3 * _tokens) * sizeof(uint));
    public uint ArgumentSize => checked((uint)(4 + 3 * _tokens) * sizeof(uint));
    public string Prepare { get; }
    public string? Gather { get; }
    public int StepsPerRound => _privateWords == 0 ? 1 : 16;
    public int PipelineCount => _privateWords == 0 ? _tokens + 1 : 2;

    internal ComputeWavefrontCompilation(IReadOnlyList<ComputeShaderCompilation> stages, Module[] modules,
        ShaderTarget target, uint privateWords)
    {
        _tokens = stages.Count - 1;
        _target = target;
        _privateWords = privateWords;
        _sources = new(() => Compile(stages, modules));
        Prepare = EmitPrepare();
        if (_tokens > 2) Gather = EmitGather();
    }

    public string GetStage(int index)
    {
        if ((uint)index > _tokens) throw new ArgumentOutOfRangeException(nameof(index));
        return _sources.Value[_privateWords == 0 || index == 0 ? index : 1];
    }

    private string[] Compile(IReadOnlyList<ComputeShaderCompilation> stages, Module[] inputs)
    {
        var limits = _target.ResourceLimits;
        var backend = WgslBackend.Instance;
        var modules = new Module[stages.Count];
        for (var i = 0; i < stages.Count; i++) {
            var stage = stages[i];
            if (stage.Bindings.Count(b => b.Space == AddressSpace.Storage) >= limits.GetStorageBufferLimit(ShaderStage.Compute))
                throw new NotSupportedException("The wavefront queue exceeds the target storage buffer count.");
            backend.ValidateInput(inputs[i], _target);
            modules[i] = backend.Prepare(CanonicalShaderPipeline.Prepare(inputs[i]), _target);
            backend.ValidatePrepared(modules[i], _target);
        }
        var sources = new string[PipelineCount];
        for (var i = 0; i < sources.Length; i++) {
            sources[i] = EmitStage(modules, stages[i], i);
            backend.ValidateArtifact(sources[i], _target);
        }
        return sources;
    }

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
            pending: array<atomic<u32>, {{_tokens}}>,
            lengths: array<u32, {{_tokens}}>,
            offsets: array<u32, {{_tokens}}>,
            items: array<u32>,
        }
        @group(0) @binding({{binding}}) var<storage, read_write> sia_queue: SiaWavefront;

        """;

    private string EmitPrepare() => Queue(0) + $$"""
        @group(0) @binding(1) var<storage, read_write> sia_args: array<u32>;

        fn dispatch_args(slot: u32, count: u32) {
            let groups = (count + 127u) / 128u;
            sia_args[slot] = min(65535u, groups);
            sia_args[slot + 1u] = max(1u, (groups + 65534u) / 65535u);
            sia_args[slot + 2u] = 1u;
        }

        @compute @workgroup_size(1)
        fn prepare() {
            var total = 0u;
            for (var t = 0u; t < {{_tokens}}u; t++) {
                let n = atomicExchange(&sia_queue.pending[t], 0u);
                sia_queue.lengths[t] = n;
                sia_queue.offsets[t] = total;
                total += n;
                {{(_privateWords == 0 ? "dispatch_args(4u + 3u * t, n);" : "")}}
            }
            {{(_privateWords != 0 ? "dispatch_args(4u, total);" : "")}}
            sia_queue.scanCount = sia_queue.activeCount;
            sia_queue.activeCount = total;
            sia_args[0] = total;
            {{(_tokens <= 2 ? "sia_queue.bank = sia_queue.capacity - sia_queue.bank;" :
                "dispatch_args(1u, select(0u, sia_queue.scanCount, total > 0u));")}}
        }
        """;

    private string EmitGather() => Queue(0) + """
        @group(0) @binding(1) var<storage, read> sia_tokens: array<u32>;

        @compute @workgroup_size(128)
        fn gather(@builtin(global_invocation_id) gid: vec3<u32>, @builtin(num_workgroups) groups: vec3<u32>) {
            let pos = gid.x + gid.y * groups.x * 128u;
            if (pos >= sia_queue.scanCount) { return; }
            let n = sia_queue.capacity;
            let rank = sia_queue.items[2u * n + pos];
            if (rank == 0xffffffffu) { return; }
            let id = sia_queue.items[n + pos];
            let bucket = sia_tokens[id] - 1u;
            sia_queue.items[sia_queue.offsets[bucket] + rank] = id;
        }
        """;

    private string EmitStage(Module[] modules, ComputeShaderCompilation stage, int index)
    {
        var module = modules[index];
        var entry = module.Functions.Single(f => f.Stage == ShaderStage.Compute);
        var batch = index > 0 && _privateWords > 0;
        var entries = batch ? modules.Skip(1).Select(m => m.Functions.Single()).ToArray() : [entry];
        var functions = module.Functions.Where(f => f != entry).ToList();
        foreach (var source in entries) {
            var function = new ShaderFunction(source.Name) { Body = source.Body };
            function.Arguments.AddRange(source.Arguments.Select(a => a with { Binding = null }));
            functions.Add(function);
        }
        var body = WgslWriter.Emit(module.WithFunctions(functions));
        var binding = stage.Bindings[^1].Binding;
        var frame = module.Globals.Single(g => batch ? g.Name == "sia_frame" : g.Binding?.Binding == binding).Name;
        if (batch)
            body += $"@group(0) @binding({binding}) var<storage, read_write> sia_frames: array<u32>;\n";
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
        var resume = batch ? $$"""
            for (var field = 0u; field < {{_privateWords}}u; field++) {
                {{frame}}.data[field] = sia_frames[field * capacity + id];
            }
            token = {{frame}}.data[0] - 1u;
            for (var step = 0u; step < {{StepsPerRound}}u && token < {{_tokens}}u; step++) {
                {{string.Join("\n", entries.Select((f, i) => $"if (token == {i}u) {{ {Invoke(f)} }}"))}}
                token = {{frame}}.data[0] - 1u;
            }
            sia_frames[id] = {{frame}}.data[0];
            if (token < {{_tokens}}u) {
                for (var field = 1u; field < {{_privateWords}}u; field++) {
                    sia_frames[field * capacity + id] = {{frame}}.data[field];
                }
            }
            """ : $"{Invoke(entry)}\ntoken = {frame}.data[id] - 1u;";
        var groupSize = index == 0 ? $"{local.X}, {local.Y}, {local.Z}" : "128";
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
                sia_queue.activeCount = capacity;
            }
            {{Invoke(entry)}}
            let token = {{frame}}.data[id] - 1u;
            """ : $$"""
            let domain = vec3<u32>(sia_queue.groupsX, sia_queue.groupsY, sia_queue.groupsZ);
            let extent = domain * {{size}};
            let capacity = sia_queue.capacity;
            let lane = gid.x + gid.y * groups.x * 128u;
            let valid = lane < {{(batch ? "sia_queue.activeCount" : $"sia_queue.lengths[{index - 1}]")}};
            let pos = sia_queue.offsets[{{index - 1}}] + lane;
            var id = 0u;
            var token = 0xffffffffu;
            if (valid) {
                id = sia_queue.items[{{InputIndex(index)}}];
                let row = id / extent.x;
                let logical = vec3<u32>(id % extent.x, row % extent.y, row / extent.y);
                {{resume}}
            }
            """;
        var scatter = _tokens <= 2 ? $$"""
            if (alive) {
                let dst = {{(_tokens == 1 ? "rank" : "select(rank, capacity - 1u - rank, token == 1u)")}};
                sia_queue.items[capacity - sia_queue.bank + dst] = id;
            }
            """ : """
            if (valid) {
                sia_queue.items[capacity + pos] = id;
                sia_queue.items[2u * capacity + pos] = rank;
            }
            """;
        return body + Queue(binding + 1) + $$"""
            var<workgroup> sia_histogram: array<atomic<u32>, {{_tokens}}>;

            @compute @workgroup_size({{groupSize}})
            fn sia_wavefront(@builtin(global_invocation_id) gid: vec3<u32>, @builtin(num_workgroups) groups: vec3<u32>) {
                {{init}}
                let alive = token < {{_tokens}}u;
                var rank = 0xffffffffu;
                if (alive) {
                    rank = atomicAdd(&sia_histogram[token], 1u);
                }
                workgroupBarrier();
                if (rank == 0u) {
                    let count = atomicLoad(&sia_histogram[token]);
                    let base = atomicAdd(&sia_queue.pending[token], count);
                    atomicStore(&sia_histogram[token], base);
                }
                workgroupBarrier();
                if (alive) {
                    rank += atomicLoad(&sia_histogram[token]);
                }
                {{scatter}}
            }
            """;
    }

    private string InputIndex(int index)
    {
        if (_tokens > 2) return "pos";
        if (_tokens == 2 && _privateWords > 0)
            return "sia_queue.bank + select(lane, capacity - 1u - (lane - sia_queue.lengths[0]), lane >= sia_queue.lengths[0])";
        return index == 1 ? "sia_queue.bank + lane" : "sia_queue.bank + capacity - 1u - lane";
    }
}
