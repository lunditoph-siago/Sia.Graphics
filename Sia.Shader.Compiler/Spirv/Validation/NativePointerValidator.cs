using Sia.Shader.Compiler.Translation;
using Sia.Shader.Compiler.Translation.IR;
using Sia.Shader.Compiler.Translation.IR.ControlFlow;
using Sia.Shader.Compiler.Translation.Proc;

namespace Sia.Shader.Compiler.Spirv;

internal static class NativePointerValidator
{
    public static void Validate(ControlFlowFunction graph, Module module, bool fullVariablePointers)
        => Check(graph, module, fullVariablePointers, checkOrigins: true);

    public static void ValidateBeforeExpansion(ControlFlowFunction graph, Module module, bool fullVariablePointers)
        => Check(graph, module, fullVariablePointers, checkOrigins: false);

    private static void Check(ControlFlowFunction graph, Module module, bool fullVariablePointers, bool checkOrigins)
    {
        var origins = PointerAliasAnalysis.Origins(module, graph);
        bool Matrix(ShaderType type) => type switch {
            ShaderType.Matrix => true,
            ShaderType.Array array => Matrix(array.Element),
            ShaderType.Structure structure => structure.Members.Any(m => Matrix(m.Type)),
            _ => false
        };
        void Check(SsaValue value)
        {
            if (value.Type is not ShaderType.Pointer pointer) return;
            void Require(bool valid, string reason)
            {
                if (!valid) throw new ShaderException(DiagnosticStage.SpirvParse, "Native " + graph.Signature.Name + ": " + reason);
            }
            Require(pointer.Space is AddressSpace.Storage or AddressSpace.Workgroup, "Variable pointers require storage or workgroup memory.");
            Require(pointer.Space != AddressSpace.Workgroup || fullVariablePointers, "Workgroup pointer return requires the full VariablePointers capability.");
            Require(!Matrix(pointer.Base), "Variable pointers cannot point to objects containing matrices.");
            if (fullVariablePointers || !checkOrigins) return;
            var roots = origins[value.Id];
            if (roots.Any(r => r.Parameter >= 0)) return;
            Require(roots.Count != 0 && roots.Count(r => !r.IsNull && !r.IsUndefined) <= 1
                && roots.All(r => r.IsNull || r.IsUndefined || r.Global is { } name && module.Globals.Any(g => g.Name == name && g.Type is ShaderType.Structure)),
                "VariablePointersStorageBuffer selections must remain within one storage buffer structure.");
        }
        foreach (var parameter in graph.Blocks.SelectMany(b => b.Parameters)) Check(parameter);
        foreach (var instruction in graph.Blocks.SelectMany(b => b.Instructions))
            if (instruction.Operation is ValueOperation.Load or ValueOperation.Binary or ValueOperation.Construct && instruction.Result is { Type: ShaderType.Pointer } address) Check(address);
        if (checkOrigins) {
            foreach (var instruction in graph.Blocks.SelectMany(b => b.Instructions))
                if (instruction.Operation is ValueOperation.Binary { Operator: "+", Left.Type: ShaderType.Pointer }
                    && origins.GetValueOrDefault(instruction.Operation.Operands.First().Id)?.Any(r => r.IsNull) == true)
                    throw new ShaderException(DiagnosticStage.SpirvParse, "Access chains based on null pointers require separate address semantics.", instruction.Span);
            var definitions = graph.Blocks.SelectMany(b => b.Instructions).Where(i => i.Result is not null).ToDictionary(i => i.Result!.Value.Id);
            SsaValue Source(SsaValue value)
            {
                while (definitions.GetValueOrDefault(value.Id)?.Operation is ValueOperation.Let alias) value = alias.Value;
                return value;
            }
            foreach (var instruction in definitions.Values)
                if (instruction.Operation is ValueOperation.Binary { Left.Type: ShaderType.Pointer { Space: AddressSpace.Storage }, Right.Type: ShaderType.Pointer } binary
                    && Source(binary.Left) != Source(binary.Right)
                    && origins[binary.Left.Id].Any(a => a.Global is not null && origins[binary.Right.Id].Any(b => b.Global is not null && a.Global != b.Global)))
                    throw new ShaderException(DiagnosticStage.SpirvParse,
                        "Cross-buffer pointer comparison requires address equivalence for potentially aliased bindings.", instruction.Span);
        }
        foreach (var returned in graph.Blocks.Select(b => b.Terminator).OfType<ControlFlowTerminator.Return>())
            if (returned.Value is { Type: ShaderType.Pointer } address) Check(address);
    }
}
