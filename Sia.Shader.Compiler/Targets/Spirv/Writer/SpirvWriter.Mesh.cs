using Sia.Shader.Compiler.Translation.IR;

namespace Sia.Shader.Compiler.Spirv;

public static partial class SpirvWriter
{
    private sealed partial class Writer
    {
        private readonly Dictionary<MeshOutputField, uint> _meshOutputs = [];
        private uint MeshOutput(MeshOutputField field)
        {
            if (_meshOutputs.TryGetValue(field, out var known)) return known;
            var array = Id(); _declarations.Add(I(Op.TypeArray, array, Type(field.Type), Constant(Expression.U32(field.Capacity))));
            var variable = Id(); _declarations.Add(I(Op.Variable, Pointer(array, 3), variable, 3));
            Name(variable, field.Name); InterfaceDecorations(variable, EntryAbi.MeshInterfaces[field]);
            _meshOutputs.Add(field, variable); return variable;
        }

        private sealed partial class FunctionEmitter
        {
            private void TaskDispatch(Statement.TaskDispatch dispatch)
            {
                var dimensions = Value(dispatch.Dimensions);
                var counts = Enumerable.Range(0, 3).Select(i => Result(Op.CompositeExtract, ShaderType.U32, dimensions, (uint)i)).ToArray();
                if (dispatch.Payload is { } name) {
                    var payload = owner._globals[name].Id;
                    owner._functionGlobalUses[functionId].Add(payload);
                    Add(Op.EmitMeshTasksEXT, [.. counts, payload]);
                }
                else Add(Op.EmitMeshTasksEXT, counts);
                _terminated = true;
            }
        }
    }
}
