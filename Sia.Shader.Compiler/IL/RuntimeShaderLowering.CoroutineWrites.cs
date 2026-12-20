using Sia.Shader.Compiler.Legalization;
using Sia.Shader.Compiler.Model;
using Sia.Shader.Compiler.Translation;
using Sia.Shader.Compiler.Translation.IR;
using Sia.Shader.Compiler.Translation.IR.ControlFlow;

namespace Sia.Shader.Compiler.IL;

internal sealed partial class RuntimeShaderLowering
{
    private bool HasDisjointWrites(ShaderKernel kernel, KernelAbiLayout layout, CoroutinePlan plan,
        out WavefrontEntryRange entryRange)
    {
        entryRange = default;
        var blocks = plan.Graph.Blocks.Select(block =>
            plan.Resumes.TryGetValue(block.Instructions[^1].Offset, out var next)
                ? block with { Instructions = block.Instructions.SkipLast(1).ToArray(), Successors = [next] }
                : block).ToArray();
        ControlFlowFunction graph;
        try {
            var source = ReadCanonical(kernel with { ControlFlowGraph = new(blocks) }, layout);
            if (source.Functions.Count != 1) return false;
            graph = source.Functions[kernel.Name];
        }
        catch (Exception e) when (e is InvalidDataException or NotSupportedException or ShaderException) {
            return false;
        }

        var id = graph.Signature.Arguments.SingleOrDefault(a => a.Binding?.Builtin == "global_invocation_id");
        if (id is null) return false;
        var instructions = graph.Blocks.SelectMany(static b => b.Instructions).ToArray();
        var definitions = instructions.Where(static i => i.Result.HasValue)
            .ToDictionary(static i => i.Result!.Value.Id, static i => i.Operation);
        var offsets = new Dictionary<string, uint>(StringComparer.Ordinal);
        foreach (var instruction in instructions) {
            if ((instruction.Effects & ShaderEffects.WriteMemory) == 0 || instruction.Operation is ValueOperation.Local)
                continue;
            if (instruction.Operation is not ValueOperation.Store store) return false;
            if (store.Pointer.Type is ShaderType.Pointer { Space: AddressSpace.Function }) continue;
            if (Address(store.Pointer) is not { } address) return false;
            if (offsets.TryGetValue(address.Buffer, out var previous) && previous != address.Offset) return false;
            offsets[address.Buffer] = address.Offset;
        }
        if (offsets.Count == 1) {
            var (buffer, output) = offsets.Single();
            entryRange = EntryRange(buffer, output);
        }
        return offsets.Count != 0;

        (string Buffer, uint Offset)? Address(SsaValue pointer) =>
            pointer.Type is ShaderType.Pointer { Space: AddressSpace.Storage } &&
            Resolve(pointer) is ValueOperation.Access element &&
            Resolve(element.Base) is ValueOperation.Member { Name: "data" } member &&
            Resolve(member.Base) is ValueOperation.Symbol buffer &&
            Offset(element.Index) is { } offset ? (buffer.Name, offset) : null;

        WavefrontEntryRange EntryRange(string buffer, uint output)
        {
            var capacity = uint.MaxValue;
            var maxOffset = output;
            foreach (var instruction in instructions) {
                if ((instruction.Effects & ~(ShaderEffects.ReadMemory | ShaderEffects.WriteMemory)) != 0) return default;
                if ((instruction.Effects & ShaderEffects.ReadMemory) == 0) continue;
                if (instruction.Operation is not ValueOperation.Load load) return default;
                if (load.Pointer.Type is ShaderType.Pointer { Space: AddressSpace.Function or AddressSpace.Uniform }) continue;
                if (Address(load.Pointer) is not { } input || input.Buffer != buffer) return default;
                maxOffset = Math.Max(maxOffset, input.Offset);
                if (input.Offset != output)
                    capacity = Math.Min(capacity, Math.Max(input.Offset, output) - Math.Min(input.Offset, output));
            }
            return new(Math.Min(capacity, uint.MaxValue - maxOffset), maxOffset);
        }

        ValueOperation? Resolve(SsaValue value)
        {
            while (definitions.TryGetValue(value.Id, out var op)) {
                if (op is ValueOperation.Let alias) value = alias.Value;
                else if (op is ValueOperation.Convert { Bitcast: true } cast &&
                    (cast.Operand.Type == ShaderType.I32 || cast.Operand.Type == ShaderType.U32) &&
                    (value.Type == ShaderType.I32 || value.Type == ShaderType.U32)) value = cast.Operand;
                else return op;
            }
            return null;
        }

        uint? Constant(SsaValue value) => Resolve(value) switch {
            ValueOperation.Literal { Value: uint u } => u,
            ValueOperation.Literal { Value: int i } => unchecked((uint)i),
            _ => null
        };

        bool IsX(SsaValue value) => Resolve(value) is ValueOperation.Access component &&
            Constant(component.Index) == 0 && Resolve(component.Base) is ValueOperation.Symbol s && s.Name == id.Name;

        uint? Offset(SsaValue value)
        {
            if (IsX(value)) return 0;
            if (Resolve(value) is not ValueOperation.Binary { Operator: "+" } sum) return null;
            if (IsX(sum.Left)) return Constant(sum.Right);
            return IsX(sum.Right) ? Constant(sum.Left) : null;
        }
    }
}
