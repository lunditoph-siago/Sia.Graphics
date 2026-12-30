using Sia.Shader.Compiler.Translation.IR;
using Sia.Shader.Compiler.Translation.IR.ControlFlow;

namespace Sia.Shader.Compiler.Spirv;

internal sealed partial class SpirvSynchronizationLowering
{
    public static void Run(ControlFlowFunction graph, Module module)
    {
        foreach (var block in graph.Blocks) {
            var output = new List<ControlFlowInstruction>();
            foreach (var instruction in block.Instructions) {
                var operation = instruction.Operation;
                if (operation is ValueOperation.Barrier barrier)
                    operation = barrier with {
                        NativeMemory = barrier.NativeMemory ?? BarrierMemory(
                            barrier.Control,
                            barrier.Storage,
                            barrier.Workgroup,
                            barrier.Texture,
                            barrier.Subgroup)
                    };
                else if (operation is ValueOperation.Builtin builtin) {
                    if (BarrierName(builtin.Function)) {
                        operation = ControlBarrier(
                            storage: builtin.Function == "storageBarrier",
                            workgroup: builtin.Function == "workgroupBarrier",
                            texture: builtin.Function == "textureBarrier",
                            subgroup: builtin.Function == "subgroupBarrier");
                    }
                    else {
                        var atomic = DefaultAtomic(builtin.Function, builtin.Arguments.Count == 0 ? null : builtin.Arguments[0].Type,
                            builtin.AtomicMemory, builtin.MemoryAccess, module.VulkanMemoryModel);
                        if (builtin.Function == "workgroupUniformLoad") {
                            var pointer = builtin.Arguments.Single();
                            var sync = instruction with {
                                Result = null,
                                Operation = ControlBarrier(workgroup: true)
                            };
                            output.Add(sync);
                            operation = pointer.Type is ShaderType.Pointer { Base: ShaderType.Atomic }
                                ? new ValueOperation.Builtin("atomicLoad", [pointer], builtin.ReturnType, atomic)
                                : new ValueOperation.Load(pointer, builtin.MemoryAccess);
                            output.Add(instruction with { Operation = operation }); output.Add(sync); continue;
                        }
                        operation = builtin with { AtomicMemory = atomic };
                    }
                }
                output.Add(operation == instruction.Operation ? instruction : instruction with { Operation = operation });
            }
            block.Instructions.Clear(); block.Instructions.AddRange(output);
        }

        static ValueOperation.Barrier ControlBarrier(
            bool storage = false,
            bool workgroup = false,
            bool texture = false,
            bool subgroup = false)
            => new(
                Control: true,
                storage,
                workgroup,
                texture,
                subgroup,
                BarrierMemory(control: true, storage, workgroup, texture, subgroup));
    }
}
