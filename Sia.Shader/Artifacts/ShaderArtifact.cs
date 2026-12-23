using Sia.Shader.Layout;

namespace Sia.Shader.Artifacts;

/// <summary>One target and stage. Bindings are ordered by logical slot, independently of native indices.</summary>
public sealed class ShaderArtifact
{
    public ShaderTarget Target { get; }
    public ShaderEntry Entry { get; }
    public ShaderLayout Layout { get; }
    public ReadOnlyMemory<byte> Code { get; }
    public ReadOnlyMemory<PhysicalBinding> Bindings { get; }

    public ShaderArtifact(ShaderTarget target, ShaderEntry entry, ShaderLayout layout,
        ReadOnlySpan<byte> code, ReadOnlySpan<PhysicalBinding> bindings)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentException.ThrowIfNullOrWhiteSpace(entry.Name);
        if (!Enum.IsDefined(target) || code.IsEmpty)
            throw new ArgumentException("Expected a nonempty shader and a known target.");
        var compute = entry.Stage == ShaderStage.Compute;
        if (entry.Stage is not (ShaderStage.Compute or ShaderStage.Vertex or ShaderStage.Fragment)
            || compute != entry.Workgroup.HasValue
            || entry.Workgroup is { } size && (size.X == 0 || size.Y == 0 || size.Z == 0))
            throw new ArgumentException("Invalid entry stage or workgroup.", nameof(entry));

        var logical = layout.GetBindings();
        if (bindings.Length != logical.Length)
            throw new ArgumentException("Every logical slot needs a physical binding.", nameof(bindings));
        var locations = new HashSet<(uint, uint, RegisterClass)>();
        for (var i = 0; i < bindings.Length; i++) {
            var b = bindings[i];
            var info = logical[i];
            var register = PhysicalBinding.RegisterFor(target, info);
            var stages = compute ? ShaderVisibility.Compute : ShaderVisibility.Vertex | ShaderVisibility.Fragment;
            if (info.Slot != b.Slot || b.Register != register || b.Visibility == 0
                || (b.Visibility & ~stages) != 0 || !locations.Add((b.Group, b.Index, register)))
                throw new ArgumentException($"Incompatible physical binding at slot {info.Slot.Index}.");
            if (b.Kind != info.Kind)
                throw new NotSupportedException($"Slot {info.Slot.Index} requires a resource conversion.");
            if (info.Kind == BindingKind.UniformBuffer && b.MinimumSize > info.Data!.ByteSize)
                throw new ArgumentException("The packed constants do not cover the shader block.");
        }
        Target = target;
        Entry = entry;
        Layout = layout;
        Code = code.ToArray();
        Bindings = bindings.ToArray();
    }
}

public sealed class ShaderSet
{
    private readonly Dictionary<ShaderTarget, ShaderArtifact> _artifacts = [];
    public ShaderLayout Layout { get; }
    public ShaderStage Stage { get; }

    public ShaderSet(params ReadOnlySpan<ShaderArtifact> artifacts)
    {
        if (artifacts.IsEmpty) throw new ArgumentException("No shader artifacts.", nameof(artifacts));
        Layout = artifacts[0].Layout;
        Stage = artifacts[0].Entry.Stage;
        foreach (var artifact in artifacts) {
            if (artifact.Entry.Stage != Stage || !Layout.Matches(artifact.Layout))
                throw new ArgumentException("All targets must implement the same stage and logical layout.");
            _artifacts.Add(artifact.Target, artifact);
        }
    }

    public ShaderArtifact Get(ShaderTarget target) => _artifacts.TryGetValue(target, out var value)
        ? value : throw new NotSupportedException($"No {target} artifact for {Stage}.");
}
