using Sia.Shader.Compiler.Translation.IR;

namespace Sia.Shader.Compiler.Spirv;

public static partial class SpirvWriter
{
    private sealed partial class Writer
    {
        private readonly Dictionary<(uint Function, EntryInterfaceField Field), uint> _entryInterfaceVariables = [];
        private readonly HashSet<uint> _workgroupBuiltins = [];
        private void InterfaceDecorations(uint id, SpirvInterfaceMetadata metadata)
        {
            _capabilities.UnionWith(metadata.Capabilities); _extensions.UnionWith(metadata.Extensions);
            foreach (var decoration in metadata.Decorations) Decorate(id, decoration.Decoration, decoration.Operands.ToArray());
        }
        private void EmitEntryPoint(SpirvEntryWrapper wrapper)
        {
            var metadata = EntryAbi.Entries[wrapper.Entry.Name];
            var signature = wrapper.Function.Graph.Signature;
            var id = _functions[signature.Name].Id;
            var interfaces = new List<uint>();
            foreach (var field in wrapper.Interfaces) {
                var prepared = metadata.Interfaces[field]; uint storage = prepared.Storage, variable = Id();
                _declarations.Add(I(Op.Variable, Pointer(Type(field.Type), storage), variable, storage));
                _entryInterfaceVariables.Add((id, field), variable);
                interfaces.Add(variable); Name(variable, field.Name); InterfaceDecorations(variable, prepared);
            }
            _functionGlobalUses[id] = []; _functionCalls[id] = [];
            new FunctionEmitter(this, id, signature).EmitCanonical(wrapper.Function);
            if (metadata.IncludeGlobalInterfaces) {
                var visited = new HashSet<uint>();
                void Collect(uint fn) { if (!visited.Add(fn)) return; interfaces.AddRange(_functionGlobalUses[fn]); foreach (var callee in _functionCalls[fn]) Collect(callee); }
                Collect(id);
                if (metadata.TaskPayload is string payload) interfaces.Add(_globals[payload].Id);
            }
            _entryPoints.Add(I(Op.EntryPoint, new uint[] { metadata.Stage, id }.Concat(SpirvBinary.StringWords(metadata.Name)).Concat(interfaces.Distinct()).ToArray()));
            if (metadata.WorkgroupBuiltin is { } builtin) {
                var value = EmitSpecialization(builtin);
                if (_workgroupBuiltins.Add(value)) Decorate(value, 11, 25);
            }
            foreach (var mode in metadata.Modes) {
                var operands = mode.Values is { } values ? values.Select(EmitSpecialization).ToArray() : mode.Literals.ToArray();
                _executionModes.Add(I(mode.Values is null ? Op.ExecutionMode : Op.ExecutionModeId, new[] { id, mode.Mode }.Concat(operands).ToArray()));
            }
        }
    }
}
