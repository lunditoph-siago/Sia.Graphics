using Sia.Shader.Artifacts;
using Sia.Shader.Compiler.Hlsl;
using Sia.Shader.Compiler.Spirv;
using Sia.Shader.Compiler.Translation;
using Sia.Shader.Compiler.Translation.IR.ControlFlow;
using Sia.Shader.Compiler.Wgsl;
using Sia.Shader.Compiler.Model;
using Sia.Shader.Compiler.Translation.IR;
using Sia.Shader.Layout;
using Target = Sia.Shader.Artifacts.ShaderTarget;

namespace Sia.Shader.Compiler;

/// <summary>A linked program. All targets use the same packed uniform ABI and logical parameter order.</summary>
public sealed class PortableProgram
{
    public sealed record Resource(string Name, BindingInfo Binding, ShaderVisibility Visibility,
        uint MinimumSize, IReadOnlyList<ComputeScalarParameter> Scalars);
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

        public string WriteWgsl() => WgslWriter.WriteCanonical(_canonical.Value, ShaderTarget.Default);
        public byte[] WriteSpirv() => SpirvWriter.WriteCanonical(_canonical.Value, ShaderTarget.Default, null);
        public string WriteHlsl() => HlslWriter.Write(_module, _fragmentInputs);
    }

    public IReadOnlyList<Stage> Stages { get; }
    public IReadOnlyList<Resource> Resources { get; }
    public ShaderLayout Layout { get; }
    public IReadOnlyList<string> ArgumentOrder { get; }

    internal PortableProgram(List<Stage> stages, List<Resource> resources, List<KernelParameter> arguments)
    {
        Stages = stages.AsReadOnly();
        Resources = resources.AsReadOnly();
        ArgumentOrder = arguments.ConvertAll(static p => p.Name).AsReadOnly();
        Layout = ShaderLayout.Create([.. resources.Select(static r => r.Binding)]);
    }

    public static PortableProgram Compile(ReadOnlyMemory<byte> assembly, ReadOnlyMemory<byte> intrinsics,
        ShaderKernel entry, ShaderKernel? fragment = null)
        => new ProgramLinker(assembly, intrinsics).Link(entry, fragment);

    public PhysicalBinding[] GetBindings(Target target) => [.. Resources.Select(resource => {
        var info = resource.Binding;
        var register = PhysicalBinding.RegisterFor(target, info);
        return new PhysicalBinding(info.Slot, 0, (uint)info.Slot.Index, register, info.Kind, resource.MinimumSize, resource.Visibility);
    })];
}
