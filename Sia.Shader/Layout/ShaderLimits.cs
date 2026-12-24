using Sia.Shader.Artifacts;

namespace Sia.Shader.Layout;

/// <summary>Device buffer limits shared by offline planning and runtime pipeline validation.</summary>
public record ShaderLimits
{
    public bool SupportsStorageBuffers { get; init; } = true;
    public int MaxStorageBuffersPerShaderStage { get; init; } = int.MaxValue;
    public int MaxStorageBuffersInVertexStage { get; init; } = int.MaxValue;
    public int MaxStorageBuffersInFragmentStage { get; init; } = int.MaxValue;
    public ulong MaxStorageBufferBindingSize { get; init; } = ulong.MaxValue;
    public int MaxUniformBuffersPerShaderStage { get; init; } = int.MaxValue;
    public ulong MaxUniformBufferBindingSize { get; init; } = ulong.MaxValue;

    public void Validate()
    {
        if (MaxStorageBuffersPerShaderStage < 0 || MaxStorageBuffersInVertexStage < 0 ||
            MaxStorageBuffersInFragmentStage < 0 || MaxUniformBuffersPerShaderStage < 0)
            throw new InvalidDataException("Shader target buffer limits must be non-negative.");
    }

    public int GetStorageBufferLimit(ShaderStage stage)
    {
        var stageLimit = stage switch {
            ShaderStage.Vertex => MaxStorageBuffersInVertexStage,
            ShaderStage.Fragment => MaxStorageBuffersInFragmentStage,
            ShaderStage.Compute or ShaderStage.Mesh or ShaderStage.Task => MaxStorageBuffersPerShaderStage,
            _ => throw new ArgumentOutOfRangeException(nameof(stage))
        };
        return SupportsStorageBuffers ? Math.Min(MaxStorageBuffersPerShaderStage, stageLimit) : 0;
    }

    /// <summary>Check a linked map without changing its logical or physical layout.</summary>
    public void ValidateBindings(ShaderArtifact shader)
    {
        ArgumentNullException.ThrowIfNull(shader);
        var logical = shader.Layout.GetBindings();
        var physical = shader.Bindings.Span;
        var available = CreateBudget();
        for (var i = 0; i < physical.Length; i++) {
            ref readonly var binding = ref physical[i];
            if (binding.Kind is not (BindingKind.StorageBuffer or BindingKind.UniformBuffer)) continue;
            var size = binding.Kind == BindingKind.UniformBuffer
                ? (ulong)logical[i].Data!.ByteSize
                : Math.Max((ulong)logical[i].Data!.Stride, binding.MinimumSize);
            if (!available.TryReserve(binding.Visibility, binding.Kind, size))
                throw new NotSupportedException(
                    $"Slot {binding.Slot.Index} exceeds {binding.Visibility} {binding.Kind} count or binding size limits.");
        }
    }

    public BufferBudget CreateBudget()
    {
        Validate();
        return new(this);
    }

    /// <summary>A reservation consumes one slot in every visible stage or leaves all counts intact.</summary>
    public struct BufferBudget
    {
        private readonly ulong _storageSize;
        private readonly ulong _uniformSize;
        private (int Vertex, int Fragment, int Compute) _storage;
        private (int Vertex, int Fragment, int Compute) _uniform;

        internal BufferBudget(ShaderLimits limits)
        {
            _storageSize = limits.MaxStorageBufferBindingSize;
            _uniformSize = limits.MaxUniformBufferBindingSize;
            _storage = (limits.GetStorageBufferLimit(ShaderStage.Vertex),
                limits.GetStorageBufferLimit(ShaderStage.Fragment), limits.GetStorageBufferLimit(ShaderStage.Compute));
            var uniform = limits.MaxUniformBuffersPerShaderStage;
            _uniform = (uniform, uniform, uniform);
        }

        public bool TryReserve(ShaderVisibility stages, BindingKind kind, ulong size)
        {
            if (stages == 0 || (stages & ~(ShaderVisibility.Vertex | ShaderVisibility.Fragment | ShaderVisibility.Compute)) != 0)
                throw new ArgumentOutOfRangeException(nameof(stages));
            if (kind is not (BindingKind.StorageBuffer or BindingKind.UniformBuffer))
                throw new ArgumentOutOfRangeException(nameof(kind));
            var uniform = kind == BindingKind.UniformBuffer;
            if (size > (uniform ? _uniformSize : _storageSize)) return false;
            ref var left = ref (uniform ? ref _uniform : ref _storage);
            var next = left;
            if ((stages & ShaderVisibility.Vertex) != 0 && --next.Vertex < 0 ||
                (stages & ShaderVisibility.Fragment) != 0 && --next.Fragment < 0 ||
                (stages & ShaderVisibility.Compute) != 0 && --next.Compute < 0)
                return false;
            left = next;
            return true;
        }
    }
}
