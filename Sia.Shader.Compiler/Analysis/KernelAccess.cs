using Sia.Shader.Compiler.Translation.Analysis;
using Sia.Shader.Compiler.Translation.Front;
using Sia.Shader.Compiler.Translation.IR;
using Sia.Shader.Compiler.Translation.IR.ControlFlow;
using Sia.Shader.Compiler.Translation.Valid;

namespace Sia.Shader.Compiler.Translation.Proc;

public static class KernelAccess
{
    public static IReadOnlyDictionary<ResourceBinding, StorageAccess> Analyze(Module module)
        => Analyze(module, false);

    internal static IReadOnlyDictionary<ResourceBinding, StorageAccess> Analyze(Module module, bool allowUnused,
        bool includeSampledResources = false)
    {
        ArgumentNullException.ThrowIfNull(module);
        if (module.Functions.Where(f => f.Stage is not null).ToArray() is not [{ Stage: ShaderStage.Compute }])
            throw new NotSupportedException("Buffer access analysis requires a single compute entry point.");

        var resources = new Dictionary<string, ResourceBinding>(StringComparer.Ordinal);
        var result = new Dictionary<ResourceBinding, StorageAccess>();
        foreach (var global in module.Globals) {
            if (global.Binding is not { } binding) {
                if (global.Space is AddressSpace.Storage or AddressSpace.Uniform or AddressSpace.Handle)
                    throw new NotSupportedException($"Resource '{global.Name}' has no binding.");
                continue;
            }
            if (includeSampledResources && global.Space == AddressSpace.Handle &&
                global.Type is ShaderType.Sampler or ShaderType.Image { StorageFormat: null }) {
                if (!result.TryAdd(binding, StorageAccess.Read))
                    throw new NotSupportedException($"Multiple resources at {binding}.");
                continue;
            }
            if (global.Space is not (AddressSpace.Storage or AddressSpace.Uniform))
                throw new NotSupportedException($"Expected a buffer at {binding}.");
            if (!result.TryAdd(binding, StorageAccess.None))
                throw new NotSupportedException($"Multiple resources at {binding}.");
            resources.Add(global.Name, binding);
        }

        var effects = ShaderEffectAnalysis.Compute(module);
        var reachable = ControlFlowAnalysis.EntryFunctions(module);
        foreach (var function in module.Functions.Where(f => reachable.Contains(f.Name))) {
            if (function.ReturnType is ShaderType.Pointer || function.Arguments.Any(a => a.Type is ShaderType.Pointer))
                throw new NotSupportedException($"Inline pointer helpers before analyzing '{function.Name}'.");
            if (!StructuredControlFlowReader.TryRead(function, module, out var graph, out var reason, effects) || graph is null)
                throw new NotSupportedException($"Cannot analyze '{function.Name}': {reason}.");
            ControlFlowAnalysis.RemoveUnreachable(graph);
            ControlFlowVerifier.Validate(graph, module, calleeEffects: effects);
            var origins = PointerAliasAnalysis.Origins(module, graph);
            foreach (var instruction in graph.Blocks.SelectMany(b => b.Instructions)) {
                if (instruction.Operation is not (ValueOperation.Load or ValueOperation.Store or ValueOperation.Builtin))
                    continue;
                var access = instruction.Effects & (ShaderEffects.ReadMemory | ShaderEffects.WriteMemory);
                foreach (var operand in instruction.Operation.Operands) {
                    if (operand.Type is not ShaderType.Pointer { Space: AddressSpace.Storage or AddressSpace.Uniform })
                        continue;
                    if (access == ShaderEffects.None || !origins.TryGetValue(operand.Id, out var roots) || roots.Count == 0)
                        throw new NotSupportedException($"Unknown buffer access in '{function.Name}'.");
                    foreach (var root in roots) {
                        if (root.Global is null || !resources.TryGetValue(root.Global, out var binding))
                            throw new NotSupportedException($"Unresolved buffer in '{function.Name}'.");
                        if ((access & ShaderEffects.ReadMemory) != 0) result[binding] |= StorageAccess.Read;
                        if ((access & ShaderEffects.WriteMemory) != 0) result[binding] |= StorageAccess.Write;
                    }
                }
            }
        }

        foreach (var (binding, access) in result) {
            if (!allowUnused && access == StorageAccess.None)
                throw new NotSupportedException($"No buffer access found at {binding}.");
        }
        return result;
    }
}
