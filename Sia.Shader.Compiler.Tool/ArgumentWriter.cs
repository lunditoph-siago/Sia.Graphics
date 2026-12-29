using System.Text;
using System.Text.Json;
using Sia.Shader.Compiler.Model;
using Sia.Shader.Layout;
using Resource = Sia.Shader.Compiler.PortableProgram.Resource;

namespace Sia.Shader.Compiler.Tool;

internal static class ArgumentWriter
{
    internal static string Identifier(string name)
    {
        if (string.IsNullOrEmpty(name) || !(char.IsLetter(name[0]) || name[0] == '_') ||
            name.Any(c => !char.IsLetterOrDigit(c) && c != '_'))
            throw new InvalidDataException($"Unsupported C# identifier '{name}'.");
        return name;
    }

    private static string Field(string name) => char.ToUpperInvariant(Identifier(name)[0]) + name[1..];

    private static string TypeName(ScalarKind kind) => kind switch {
        ScalarKind.Float32 => "float",
        ScalarKind.Int32 => "int",
        ScalarKind.UInt32 => "uint",
        _ => throw new NotSupportedException(kind.ToString())
    };

    private static string TypeName(ShaderScalarType type) => type switch {
        ShaderScalarType.Float32 => "float",
        ShaderScalarType.Int32 => "int",
        ShaderScalarType.UInt32 => "uint",
        ShaderScalarType.Boolean => "bool",
        _ => throw new NotSupportedException(type.ToString())
    };

    private static string Parameter(ComputeScalarParameter scalar)
    {
        var index = scalar.Name.IndexOf('.');
        return index < 0 ? scalar.Name : scalar.Name[..index];
    }

    private static string Member(ComputeScalarParameter scalar)
        => Field(scalar.Name[(scalar.Name.IndexOf('.') + 1)..].Replace('.', '_'));

    internal static string[] Write(StringBuilder output, string name, PortableProgram program, bool graph)
    {
        var args = new string[program.ArgumentOrder.Count];
        var graphArgs = new string[args.Length];
        var values = new string[args.Length];
        var order = program.ArgumentOrder.ToList();
        var types = new List<(DataLayout Layout, string Type)>();
        var bindings = new StringBuilder();
        var declarations = new StringBuilder();
        var typeNames = new List<string> { name + "Args" };
        if (graph) typeNames.Add(name + "GraphArgs");
        var names = new HashSet<string>(StringComparer.Ordinal) { "Layout", "Visit", "Declare", "Resolve" };

        bool Argument(string type, string parameter, string? graphType = null, string? resolve = null)
        {
            var position = order.IndexOf(parameter);
            if (position < 0) throw new InvalidDataException($"Missing parameter '{parameter}' in {name}.");
            // A linked scalar may appear at different offsets in the vertex and fragment blocks.
            if (args[position] != null) return false;
            var field = Field(parameter);
            if (field == name + "Args" || graph && field == name + "GraphArgs")
                throw new InvalidDataException($"Argument '{parameter}' in {name} conflicts with its generated type '{field}'.");
            if (!names.Add(field)) throw new InvalidDataException($"Duplicate argument name '{field}' in {name}.");
            args[position] = $"{type} {field}";
            graphArgs[position] = $"{graphType ?? type} {field}";
            values[position] = resolve ?? field;
            return true;
        }

        string ElementType(string type, DataLayout data)
        {
            if (data.GetFields() is [{ Components: 1, ByteOffset: 0 } single] && data.Stride == 4)
                return TypeName(single.Scalar);
            foreach (var known in types) {
                if (known.Layout.Matches(data)) return known.Type;
            }
            DataType(output, type, data);
            typeNames.Add(type);
            types.Add((data, type));
            return type;
        }

        foreach (var resource in program.Resources) {
            var info = resource.Binding;
            var slot = info.Slot.Index;
            var field = resource.Scalars.Count == 0 ? Field(resource.Name) : "Parameters";
            switch (info.Kind) {
                case BindingKind.StorageBuffer:
                    var element = ElementType(name + field + "Element", info.Data!);
                    Argument($"Slice<BufferId, {element}>", resource.Name, "RenderGraphBufferKey", $"context.GetBuffer<{element}>({field})");
                    bindings.AppendLine($"        sink.Storage({slot}, {field}, global::Sia.Graphics.Access.{info.Access});");
                    declarations.AppendLine($"        pass.{info.Access}({field}, global::Sia.RenderGraph.RenderGraphBufferUsage.Storage);");
                    break;
                case BindingKind.Texture2D:
                    Argument("TextureView<TextureId>", resource.Name, "RenderGraphTextureKey", $"context.GetTexture({field})");
                    bindings.AppendLine($"        sink.Texture({slot}, {field}, global::Sia.Graphics.Access.Read);");
                    // Resolve uses GetTexture's single-mip, single-layer default view.
                    declarations.AppendLine($"        pass.Read({field}, global::Sia.RenderGraph.RenderGraphTextureUsage.TextureBinding, new(0, 1, 0, 1));");
                    break;
                case BindingKind.Sampler:
                    Argument("SamplerDesc", resource.Name);
                    bindings.AppendLine($"        sink.Sampler({slot}, {field});");
                    break;
                case BindingKind.UniformBuffer when resource.Scalars.Count != 0:
                    bindings.AppendLine($"        sink.Constants({slot}, in this, static (in {name}Args value, scoped Span<byte> bytes) => {{");
                    foreach (var group in resource.Scalars.GroupBy(Parameter)) {
                        var parameter = Field(group.Key);
                        var composite = group.First().Name != group.Key;
                        var argument = composite ? name + parameter + "Constants" : TypeName(group.First().Type);
                        if (Argument(argument, group.Key) && composite) {
                            typeNames.Add(argument);
                            var members = new HashSet<string>(StringComparer.Ordinal) { argument };
                            if (group.Any(scalar => !members.Add(Member(scalar))))
                                throw new InvalidDataException($"Ambiguous packed fields for '{group.Key}' in {name}.");
                            var fields = group.Select(scalar => $"{TypeName(scalar.Type)} {Member(scalar)}");
                            output.AppendLine($"public readonly record struct {argument}({string.Join(", ", fields)});");
                        }
                        foreach (var scalar in group) {
                            var type = TypeName(scalar.Type);
                            var suffix = type == "float" ? "Single" : type == "int" ? "Int32" : "UInt32";
                            var path = composite ? parameter + "." + Member(scalar) : parameter;
                            var value = $"value.{path}" + (type == "bool" ? " ? 1u : 0u" : "");
                            bindings.AppendLine($"            global::System.Buffers.Binary.BinaryPrimitives.Write{suffix}LittleEndian(bytes[{scalar.ByteOffset}..], {value});");
                        }
                    }
                    bindings.AppendLine("        });");
                    break;
                case BindingKind.UniformBuffer:
                    var uniform = ElementType(name + field + "Data", info.Data!);
                    Argument(uniform, resource.Name);
                    bindings.AppendLine($"        sink.Constants({slot}, {field}, static (in {uniform} value, scoped Span<byte> bytes) => global::System.Runtime.InteropServices.MemoryMarshal.Write(bytes, in value));");
                    break;
                default:
                    throw new NotSupportedException(info.Kind.ToString());
            }
        }

        if (args.Any(static a => a == null)) throw new InvalidDataException($"Incomplete argument layout for {name}.");
        output.AppendLine($$"""
            public readonly record struct {{name}}Args({{string.Join(", ", args)}}) : IBindings<BufferId, TextureId>
            {
                public static ShaderLayout Layout { get; } = global::Sia.Shader.Layout.ShaderLayout.Create([
                    {{string.Join(",\n        ", program.Resources.Select(Binding))}}
                ]);

                public void Visit<TSink>(scoped ref TSink sink)
                    where TSink : IBindingSink<BufferId, TextureId>, allows ref struct
                {
            {{bindings}}    }
            }

            """);
        if (graph)
            output.AppendLine($$"""
                public readonly record struct {{name}}GraphArgs({{string.Join(", ", graphArgs)}}) : IGraphBindings<{{name}}Args>
                {
                    public void Declare(RenderGraphPassDeclarationBuilder pass)
                    {
                {{declarations}}    }

                    public {{name}}Args Resolve(RenderGraphPassContext context) => new({{string.Join(", ", values)}});
                }

                """);
        return [.. typeNames];
    }

    private static string Binding(Resource resource)
    {
        var info = resource.Binding;
        var data = "null";
        if (info.Data is { } layout) {
            var fields = string.Join(", ", layout.GetFields().ToArray().Select(static f =>
                $"new FieldLayout({JsonSerializer.Serialize(f.Path)}, global::Sia.Shader.Layout.ScalarKind.{f.Scalar}, {f.Components}, {f.ByteOffset})"));
            data = $"global::Sia.Shader.Layout.DataLayout.Create({layout.ByteSize}, {layout.Alignment}, {layout.Stride}, [{fields}])";
        }
        return $"new BindingInfo(new({info.Slot.Index}), global::Sia.Shader.Layout.BindingKind.{info.Kind}, global::Sia.Shader.Layout.BindingAccess.{info.Access}, {data})";
    }

    private static void DataType(StringBuilder output, string name, DataLayout data)
    {
        output.AppendLine($"[StructLayout(LayoutKind.Explicit, Size = {data.Stride})]");
        output.AppendLine($"public struct {name}\n{{");
        var members = new HashSet<string>(StringComparer.Ordinal) { name };
        foreach (var field in data.GetFields()) {
            var prefix = Field(field.Path.Replace('.', '_'));
            for (var lane = 0; lane < field.Components; lane++) {
                var member = field.Components == 1 ? prefix : prefix + "XYZW"[lane];
                if (!members.Add(member)) throw new InvalidDataException($"Ambiguous field '{member}' in {name}.");
                output.AppendLine($"    [FieldOffset({field.ByteOffset + lane * 4})] public {TypeName(field.Scalar)} {member};");
            }
        }
        output.AppendLine("}\n");
    }
}
