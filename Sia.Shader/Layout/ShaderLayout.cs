namespace Sia.Shader.Layout;

/// <summary>A process-local lookup hint. Compare complete layouts before reuse.</summary>
public readonly record struct LayoutId(ulong Value);

public sealed class ShaderLayout
{
    private readonly BindingInfo[] _bindings;

    private ShaderLayout(BindingInfo[] bindings, LayoutId id)
        => (_bindings, Id) = (bindings, id);

    public LayoutId Id { get; }
    public ReadOnlySpan<BindingInfo> GetBindings() => _bindings;

    public static ShaderLayout Create(ReadOnlySpan<BindingInfo> bindings)
    {
        var ordered = bindings.ToArray();
        Array.Sort(ordered, static (a, b) => a.Slot.Index.CompareTo(b.Slot.Index));
        var hash = new HashCode();
        var last = -1;
        foreach (var binding in ordered) {
            var buffer = binding.Kind is BindingKind.StorageBuffer or BindingKind.UniformBuffer;
            if (binding.Slot.Index <= last || !Enum.IsDefined(binding.Kind)
                || !Enum.IsDefined(binding.Access) || buffer != (binding.Data != null)
                || (binding.Kind != BindingKind.StorageBuffer && binding.Access != BindingAccess.Read))
                throw new ArgumentException($"Invalid or duplicate slot {binding.Slot.Index}.", nameof(bindings));
            last = binding.Slot.Index;
            hash.Add(binding.Slot);
            hash.Add(binding.Kind);
            hash.Add(binding.Access);
            if (binding.Data is { } data) {
                hash.Add(data.ByteSize);
                hash.Add(data.Alignment);
                hash.Add(data.Stride);
                foreach (var field in data.GetFields())
                    hash.Add(field);
            }
        }
        return new(ordered, new LayoutId(unchecked((uint)hash.ToHashCode())));
    }

    public bool TryGet(BindingSlot slot, out BindingInfo binding)
    {
        foreach (var candidate in _bindings) {
            if (candidate.Slot == slot) {
                binding = candidate;
                return true;
            }
        }
        binding = default;
        return false;
    }

    public static ShaderLayout Merge(ShaderLayout vertex, ShaderLayout fragment)
    {
        var merged = new List<BindingInfo>(vertex._bindings);
        foreach (var binding in fragment._bindings) {
            if (!vertex.TryGet(binding.Slot, out var existing))
                merged.Add(binding);
            else if (!Matches(existing, binding))
                throw new ArgumentException($"Conflicting declarations for slot {binding.Slot.Index}.");
        }
        return Create(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(merged));
    }

    public bool Matches(ShaderLayout other)
    {
        if (Id != other.Id || _bindings.Length != other._bindings.Length)
            return false;
        for (var i = 0; i < _bindings.Length; i++)
            if (!Matches(_bindings[i], other._bindings[i]))
                return false;
        return true;
    }

    private static bool Matches(BindingInfo a, BindingInfo b) =>
        a.Slot == b.Slot && a.Kind == b.Kind && a.Access == b.Access
        && (a.Data == null ? b.Data == null : b.Data != null && a.Data.Matches(b.Data));
}
