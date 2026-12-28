using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Target = Sia.Shader.Artifacts.ShaderTarget;

namespace Sia.Shader.Compiler.Tool;

internal sealed class ShaderCache
{
    private const string k_Index = "Shaders.cache";
    private readonly record struct Artifact(string Key, string Hash);
    private sealed record Index(Dictionary<string, Artifact> Artifacts, Dictionary<string, ShaderCatalogWriter.Fragment> Programs,
        bool Graph, Target[] Targets);
    private readonly Index _previous;
    private readonly Index _current;
    private readonly byte[] _identity;
    private readonly string _output;
    private readonly string _dxc;

    public ShaderCache(BuildRequest request, byte[] intrinsics)
    {
        _output = request.Output;
        var compiler = string.Join('|', typeof(ShaderCache).Module.ModuleVersionId,
            typeof(ShaderCompiler).Module.ModuleVersionId, typeof(Gpu).Module.ModuleVersionId,
            ShaderTarget.Default.Identity, Convert.ToHexString(SHA256.HashData(intrinsics)),
            Environment.Version, Environment.NewLine, CultureInfo.CurrentCulture.Name);
        _identity = SHA256.HashData(Encoding.UTF8.GetBytes(compiler));
        _previous = Read() ?? new([], [], false, []);
        _current = new([], [], request.Graph, request.Targets);
        _dxc = DxcIdentity(request);
    }

    // Check both stages before skipping the link. Layout and interpolation
    // are determined by the pair, even when only one shader body changes.
    public bool TryReuse(string name, string dependency, bool render, out ShaderCatalogWriter.Fragment fragment)
    {
        if (!_previous.Programs.TryGetValue(name, out fragment)
            || fragment is { Declaration: null } or { Arguments: null }
            || _previous.Graph != _current.Graph || !_previous.Targets.SequenceEqual(_current.Targets)) return false;
        foreach (var target in _current.Targets) {
            if (render ? !Match(ShaderStage.Vertex, target) || !Match(ShaderStage.Fragment, target)
                : !Match(ShaderStage.Compute, target)) return false;
        }
        _current.Programs.Add(name, fragment);
        return true;

        bool Match(ShaderStage stage, Target target)
        {
            var file = FileName(name, stage, target);
            var path = Path.Combine(_output, file);
            if (!_previous.Artifacts.TryGetValue(file, out var entry) || entry.Key != Key(dependency, target)
                || !File.Exists(path) || Hash(path) != entry.Hash) return false;
            _current.Artifacts[file] = entry;
            return true;
        }
    }

    public byte[]? ReuseArtifact(string file, string dependency, Target target)
    {
        if (!_previous.Artifacts.TryGetValue(file, out var entry) || entry.Key != Key(dependency, target)) return null;
        var path = Path.Combine(_output, file);
        if (!File.Exists(path)) return null;
        var data = File.ReadAllBytes(path);
        if (Convert.ToHexString(SHA256.HashData(data)) != entry.Hash) return null;
        _current.Artifacts[file] = entry;
        return data;
    }

    public void Record(string file, string dependency, Target target, byte[] code)
        => _current.Artifacts[file] = new(Key(dependency, target), Convert.ToHexString(SHA256.HashData(code)));

    public void Record(string name, ShaderCatalogWriter.Fragment fragment) => _current.Programs.Add(name, fragment);

    public static string FileName(string name, ShaderStage stage, Target target)
        => $"{name}.{stage}.{(target == Target.SpirV ? "spv" : target.ToString().ToLowerInvariant())}";

    private string Key(string dependency, Target target)
        => target == Target.Dxil ? dependency + _dxc : dependency;

    private static string DxcIdentity(BuildRequest request)
    {
        if (!request.Targets.Contains(Target.Dxil)) return "";
        // A custom executable or PATH lookup may use untracked DLLs.
        var compiler = Path.Combine(AppContext.BaseDirectory, "dxcompiler.dll");
        var validator = Path.Combine(AppContext.BaseDirectory, "dxil.dll");
        if (request.Dxc != null || !File.Exists(DxcCompiler.LocalPath) || !File.Exists(compiler) || !File.Exists(validator))
            return Guid.NewGuid().ToString();
        return Hash(DxcCompiler.LocalPath) + Hash(compiler) + Hash(validator);
    }

    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private Index? Read()
    {
        var path = Path.Combine(_output, k_Index);
        if (!File.Exists(path)) return null;
        // Check the tool identity before interpreting a previous version's schema.
        var data = File.ReadAllBytes(path).AsSpan();
        if (data.Length <= _identity.Length + SHA256.HashSizeInBytes || !data.StartsWith(_identity)) return null;
        var payload = data[(_identity.Length + SHA256.HashSizeInBytes)..];
        if (!data.Slice(_identity.Length, SHA256.HashSizeInBytes).SequenceEqual(SHA256.HashData(payload))) return null;
        try {
            return JsonSerializer.Deserialize<Index>(payload) is { Artifacts: not null, Programs: not null, Targets: not null } index
                ? index : null;
        }
        catch (JsonException) {
            return null;
        }
    }

    public void Save(string directory)
    {
        var data = JsonSerializer.SerializeToUtf8Bytes(_current);
        using var stream = File.Create(Path.Combine(directory, k_Index));
        stream.Write(_identity);
        stream.Write(SHA256.HashData(data));
        stream.Write(data);
    }
}
