using System.Text;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Sia.WebGPU.Generators;

[Generator(LanguageNames.CSharp)]
public sealed class WgpuSourceGenerator : IIncrementalGenerator
{
    private static readonly DiagnosticDescriptor s_MissingHeader = new(
        "SIAWGPU001", "WebGPU header missing",
        "Expected one readable webgpu.h or AdditionalFile marked SiaWebGpuHeader",
        "Sia.WebGPU.Generators", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor s_GenerationFailed = new(
        "SIAWGPU003", "WebGPU binding generation failed", "{0}",
        "Sia.WebGPU.Generators", DiagnosticSeverity.Error, isEnabledByDefault: true);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var header = context.AdditionalTextsProvider
            .Combine(context.AnalyzerConfigOptionsProvider)
            .Where(static pair =>
                Path.GetFileName(pair.Left.Path).Equals("webgpu.h", StringComparison.OrdinalIgnoreCase) ||
                pair.Right.GetOptions(pair.Left).TryGetValue("build_metadata.AdditionalFiles.SiaWebGpuHeader",
                    out var enabled) && string.Equals(enabled, "true", StringComparison.OrdinalIgnoreCase))
            .Select(static (pair, token) => (pair.Left.Path, Source: pair.Left.GetText(token)?.ToString()))
            .Collect()
            .Select(static (headers, _) => headers.Length == 1 ? headers[0] : default);

        context.RegisterSourceOutput(header.Combine(ClangParser.PackageRoot(context)), static (output, input) => {
            var ((path, source), packageRoot) = input;
            if (source is null) {
                output.ReportDiagnostic(Diagnostic.Create(s_MissingHeader, Location.None));
                return;
            }

            try {
                ClangParser.Initialize(packageRoot);
                var declarations = ClangWgpuHeaderParser.Parse(path, source, output.CancellationToken);
                var bindings = WgpuCodeRenderer.Render(declarations);
                output.AddSource("WebGPU.g.cs", SourceText.From(bindings, new UTF8Encoding(false)));
            }
            catch (Exception ex) when (ex is not OperationCanceledException) {
                output.ReportDiagnostic(Diagnostic.Create(s_GenerationFailed, Location.None, ex.Message));
            }
        });
    }
}
