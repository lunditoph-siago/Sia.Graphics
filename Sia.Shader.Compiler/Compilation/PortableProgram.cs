using Sia.Shader.Artifacts;
using Sia.Shader.Compiler.Hlsl;
using Sia.Shader.Compiler.Spirv;
using Sia.Shader.Compiler.Translation;
using Sia.Shader.Compiler.Translation.Back;
using Sia.Shader.Compiler.Translation.IR.ControlFlow;
using Sia.Shader.Compiler.Wgsl;
using Sia.Shader.Compiler.Model;
using Sia.Shader.Compiler.Translation.IR;
using Sia.Shader.Layout;
using Target = Sia.Shader.Artifacts.ShaderTarget;

namespace Sia.Shader.Compiler;

public sealed class PortableProgram
{
    public sealed record Resource(
        string Name,
        BindingInfo Binding,
        ShaderVisibility Visibility,
        uint MinimumSize,
        IReadOnlyList<ComputeScalarParameter> Scalars);
    public sealed class Stage
    {
        private readonly Module _module;
        private readonly List<IoBinding>? _fragmentInputs;
        private readonly Lazy<CanonicalModule> _canonical;
        public ShaderEntry Entry { get; }

        internal Stage(ShaderEntry entry, Module module, List<IoBinding>? fragmentInputs)
        {
            Entry = entry;
            _module = module;
            _fragmentInputs = fragmentInputs;
            _canonical = new(() => CanonicalShaderPipeline.Prepare(module));
        }

        public string WriteWgsl(ShaderTarget? target = null)
            => WgslWriter.WriteCanonical(_canonical.Value, target ?? ShaderTarget.Default);

        public byte[] WriteSpirv(
            ShaderTarget? target = null,
            SpirvWriteOptions? options = null)
            => SpirvWriter.WriteCanonical(_canonical.Value, target ?? ShaderTarget.Default, options);

        public string WriteHlsl() => HlslWriter.WritePrepared(_module, _fragmentInputs);

        public TArtifact Write<TPrepared, TArtifact>(
            ShaderTarget target,
            IShaderBackend<TPrepared, TArtifact> backend)
        {
            ArgumentNullException.ThrowIfNull(target);
            ArgumentNullException.ThrowIfNull(backend);
            // An external backend can mutate the IR. Keep it separate from the linked stage and its cached graphs.
            var source = _canonical.Value;
            var input = source.Declarations.WithFunctions([]);
            var graphs = new Dictionary<string, ControlFlowFunction>(source.Functions.Count, StringComparer.Ordinal);
            foreach (var function in source.Declarations.Functions) {
                var copy = function.WithBody(CopyBlock(function.Body));
                input.Functions.Add(copy);
                if (source.Functions.TryGetValue(function.Name, out var graph))
                    graphs.Add(function.Name, graph.Copy(copy));
            }
            return ShaderOutputPipeline.WriteCanonical(
                source with { Declarations = input, Functions = graphs },
                target,
                backend);
        }

        private static Block CopyBlock(Block source)
        {
            var copy = new Block();
            copy.DiagnosticFilters.AddRange(source.DiagnosticFilters);
            foreach (var statement in source.Statements) {
                copy.Statements.Add(statement switch {
                    Statement.Nested s => s with { Body = CopyBlock(s.Body) },
                    Statement.If s => s with { Accept = CopyBlock(s.Accept), Reject = CopyBlock(s.Reject) },
                    Statement.Loop s => s with { Body = CopyBlock(s.Body), Continuing = CopyBlock(s.Continuing) },
                    Statement.Switch s => s with { Cases = [.. s.Cases.Select(c => c with { Body = CopyBlock(c.Body) })] },
                    _ => statement
                });
            }
            return copy;
        }
    }

    public IReadOnlyList<Stage> Stages { get; }
    public IReadOnlyList<Resource> Resources { get; }
    public ShaderLayout Layout { get; }
    public IReadOnlyList<string> ArgumentOrder { get; }

    internal PortableProgram(
        List<Stage> stages,
        List<Resource> resources,
        List<KernelParameter> arguments)
    {
        Stages = stages.AsReadOnly();
        Resources = resources.AsReadOnly();
        ArgumentOrder = arguments.ConvertAll(static p => p.Name).AsReadOnly();
        Layout = ShaderLayout.Create([.. resources.Select(static r => r.Binding)]);
    }

    public static PortableProgram Compile(
        ReadOnlyMemory<byte> assembly,
        ReadOnlyMemory<byte> intrinsics,
        ShaderKernel entry,
        ShaderKernel? fragment = null)
        => new ProgramLinker(assembly, intrinsics).Link(entry, fragment);

    public PhysicalBinding[] GetBindings(Target target) => [.. Resources.Select(resource => {
        var info = resource.Binding;
        var register = PhysicalBinding.RegisterFor(target, info);
        return new PhysicalBinding(
            info.Slot,
            0,
            (uint)info.Slot.Index,
            register,
            info.Kind,
            resource.MinimumSize,
            resource.Visibility);
    })];
}
