using Sia.Graphics.Compute;

namespace Sia.RenderGraph;

public static class ComputePlanValidation
{
    public static IReadOnlyDictionary<ComputeKernel, CompiledComputeShader> ValidateShaders(
        this ComputePlan plan, ReadOnlySpan<CompiledComputeShader> shaders)
    {
        var available = new Dictionary<ComputeKernel, CompiledComputeShader>(shaders.Length);
        foreach (var shader in shaders) {
            ArgumentNullException.ThrowIfNull(shader);
            available[shader.Kernel] = shader;
            if (shader.Wavefront?.WavefrontKernel is { } wavefront)
                available[wavefront] = shader;
        }
        foreach (var command in plan.Commands) {
            if (command.Kernel is not { } kernel) continue;
            if (!available.TryGetValue(kernel, out var shader))
                throw new ArgumentException($"Missing shader for '{kernel.Name}'.", nameof(shaders));
            if (shader.Wavefront is { } coroutine && kernel == coroutine.WavefrontKernel) {
                for (var stage = 0; stage < coroutine.Stages.Length; ++stage) {
                    var arguments = coroutine.Arguments(stage);
                    var bindings = coroutine.Stages[stage].Bindings;
                    for (var i = 0; i < arguments.Length; i++)
                        Validate(bindings[i], arguments[i]);
                    Validate(bindings[^1], kernel.Parameters.Count - 1);
                }
            }
            else for (var i = 0; i < shader.Bindings.Count; ++i) Validate(shader.Bindings[i], i);

            void Validate(ComputeBufferBinding binding, int index)
            {
                if (command.Pass.Buffers[index].Range.Size < binding.MinimumSize)
                    throw new ArgumentException($"Binding '{kernel.Name}.{binding.Name}' requires at least " +
                        $"{binding.MinimumSize} bytes.", nameof(plan));
            }
        }
        return available;
    }
}
