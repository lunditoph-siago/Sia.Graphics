using Sia.Shader.Compiler;
using Sia.Shader.Compiler.Spirv;
using Sia.Shader.Compiler.Translation;
using Sia.Shader.Compiler.Translation.Valid;
using Sia.Shader.Compiler.Wgsl;
using Sia.Spirv.Compiler.Compilation;

namespace Sia.Spirv.Tool;

internal static class SpirvCommandLine
{
    public static int Run(IReadOnlyList<string> args)
    {
        if (args.Count == 0 || args[0] is "-h" or "--help") {
            WriteUsage();
            return args.Count == 0 ? 1 : 0;
        }
        if (args[0] is not ("compile" or "translate" or "validate")) {
            Console.Error.WriteLine($"Unknown command '{args[0]}'.");
            WriteUsage();
            return 1;
        }

        try {
            var values = ParseOptions(args.Skip(1).ToArray());
            if (args[0] is "translate" or "validate") {
                var input = GetRequired(values, "input");
                bool spirv = Path.GetExtension(input).Equals(".spv", StringComparison.OrdinalIgnoreCase);
                if (!spirv && !Path.GetExtension(input).Equals(".wgsl", StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("Input must be a .spv or .wgsl file.");
                if (args[0] == "validate") {
                    ModuleValidator.Validate(spirv ? SpirvReader.Parse(File.ReadAllBytes(input)) : WgslReader.Parse(File.ReadAllText(input)));
                }
                else {
                    var output = GetRequired(values, "output");
                    var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                    if (Path.GetFullPath(input).Equals(Path.GetFullPath(output), comparison))
                        throw new ArgumentException("Input and output must be different files.");
                    var extension = Path.GetExtension(output);
                    if (extension.Equals(".wgsl", StringComparison.OrdinalIgnoreCase)) {
                        File.WriteAllText(output, spirv
                            ? ShaderTranslator.SpirvToWgsl(File.ReadAllBytes(input), ShaderTarget.Default)
                            : ShaderTranslator.WgslToWgsl(File.ReadAllText(input), ShaderTarget.Default));
                    }
                    else if (extension.Equals(".spv", StringComparison.OrdinalIgnoreCase)) {
                        File.WriteAllBytes(output, spirv
                            ? ShaderTranslator.SpirvToSpirv(File.ReadAllBytes(input), ShaderTarget.Default)
                            : ShaderTranslator.WgslToSpirv(File.ReadAllText(input), ShaderTarget.Default));
                    }
                    else {
                        throw new ArgumentException("Output must be a .spv or .wgsl file.");
                    }
                }
                return 0;
            }
            var assemblyPath = GetRequired(values, "assembly");
            var outputPath = GetRequired(values, "output");
            var passes = values.GetValueOrDefault("passes");
            var passesFile = values.GetValueOrDefault("passes-json");
            if (passes != null && passesFile != null) {
                throw new ArgumentException("Options '--passes' and '--passes-json' cannot be combined.");
            }
            if (passesFile != null) {
                passes = SpirvPassConfiguration.Load(passesFile).LlvmPasses;
            }
            var targetProfileFile = values.GetValueOrDefault("target-profile-json");
            var variantsFile = values.GetValueOrDefault("variants-json");
            if (targetProfileFile is not null && variantsFile is not null) {
                throw new ArgumentException("Options '--target-profile-json' and '--variants-json' cannot be combined.");
            }
            string environment = values.GetValueOrDefault("target") ?? SpirvTarget.Default.Environment;
            var request = new SpirvFileCompilationRequest(assemblyPath, outputPath) {
                ToolchainDirectory = values.GetValueOrDefault("toolchain"),
                Target = ShaderTarget.Default with {
                    Spirv = new() {
                        Environment = environment,
                        Version = environment == "vulkan1.3" ? 0x00010600u : SpirvTarget.Default.Version
                    },
                    KernelAbi = ParseKernelAbi(values.GetValueOrDefault("abi") ?? "webgpu"),
                    ResourceLimits = targetProfileFile is null
                        ? ShaderResourceLimits.Default : ShaderResourceLimits.Load(targetProfileFile)
                },
                EmitWgsl = values.ContainsKey("emit-wgsl"),
                OptimizationLevel = int.Parse(
                    values.GetValueOrDefault("optimization") ?? "2",
                    System.Globalization.CultureInfo.InvariantCulture),
                LlvmPasses = passes,
                EmitLlvmIr = !values.ContainsKey("no-llvm-ir")
            };
            var compiler = new SpirvCompiler();
            var artifacts = variantsFile is null
                ? compiler.CompileAssembly(request)
                : compiler.CompileVariants(request, SpirvVariantConfiguration.Load(variantsFile).Targets);
            foreach (var artifact in artifacts) {
                var state = artifact.CacheHit ? "cached" : "compiled";
                Console.WriteLine($"SPIR-V {state}: {artifact.Kernel.QualifiedName} -> {artifact.SpirvPath}");
                if (artifact.WgslPath != null) {
                    Console.WriteLine($"WGSL {state}: {artifact.Kernel.QualifiedName} -> {artifact.WgslPath}");
                }
            }
            if (variantsFile is not null) {
                var binaries = artifacts.Select(static artifact => artifact.SpirvPath).Distinct(StringComparer.Ordinal).ToArray();
                Console.WriteLine($"SPIR-V variants: {artifacts.Count} logical artifacts, {binaries.Length} unique binaries, " +
                    $"{binaries.Sum(static path => new FileInfo(path).Length)} bytes.");
            }
            return 0;
        }
        catch (ShaderCompilationException exception) when (exception.Diagnostics.Count != 0) {
            foreach (var diagnostic in exception.Diagnostics) {
                var offset = diagnostic.IlOffset is int value ? $" IL_{value:x4}" : string.Empty;
                Console.Error.WriteLine(
                    $"{diagnostic.Method}{offset}: {diagnostic.Severity.ToString().ToLowerInvariant()} " +
                    $"{diagnostic.Id}: {diagnostic.Message}");
            }
            return 1;
        }
        catch (Exception exception) when (exception is
            ArgumentException or
            FileNotFoundException or
            InvalidDataException or
            IOException or
            ShaderException or
            ShaderCompilationException) {
            Console.Error.WriteLine(exception.Message);
            return 1;
        }
    }

    private static Dictionary<string, string?> ParseOptions(IReadOnlyList<string> args)
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        for (var index = 0; index < args.Count; index++) {
            var argument = args[index];
            if (!argument.StartsWith("--", StringComparison.Ordinal)) {
                throw new ArgumentException($"Unexpected argument '{argument}'.");
            }
            var name = argument[2..];
            if (name is "emit-wgsl" or "no-llvm-ir") {
                values[name] = null;
                continue;
            }
            if (++index >= args.Count) {
                throw new ArgumentException($"Option '--{name}' requires a value.");
            }
            values[name] = args[index];
        }
        return values;
    }

    private static string GetRequired(
        IReadOnlyDictionary<string, string?> values,
        string name)
    {
        if (!values.TryGetValue(name, out var value) || string.IsNullOrWhiteSpace(value)) {
            throw new ArgumentException($"Option '--{name}' is required.");
        }
        return value;
    }

    private static KernelAbi ParseKernelAbi(string value) => value switch {
        "vulkan" => KernelAbi.Vulkan,
        "webgpu" => KernelAbi.WebGpu,
        _ => throw new ArgumentException(
            $"SPIR-V kernel ABI '{value}' is not supported. Use 'vulkan' or 'webgpu'.")
    };

    private static void WriteUsage()
    {
        Console.WriteLine("Usage: sia-spirv translate --input <file.spv|file.wgsl> --output <file.wgsl|file.spv>");
        Console.WriteLine("       sia-spirv validate --input <file.spv|file.wgsl>");
        Console.WriteLine(
            "Usage: sia-spirv compile --assembly <path> --output <directory> " +
            "[--toolchain <directory>] [--target vulkan1.2|vulkan1.3] " +
            "[--abi vulkan|webgpu] [--emit-wgsl] " +
            "[--optimization 0..3] [--passes <pipeline>] [--passes-json <path>] " +
            "[--target-profile-json <path> | --variants-json <path>] " +
            "[--no-llvm-ir]");
    }
}
