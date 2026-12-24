using System.Text;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Sia.Vulkan.Generators;

[Generator(LanguageNames.CSharp)]
public sealed class VulkanSourceGenerator : IIncrementalGenerator
{
    private static readonly DiagnosticDescriptor s_GenerationFailed = new(
        "SIAVK001", "Vulkan binding generation failed", "{0}",
        "Sia.Vulkan.Generators", DiagnosticSeverity.Error, isEnabledByDefault: true);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var files = context.AdditionalTextsProvider
            .Where(static file => Path.GetFileName(file.Path) is
                "Bindings.json" or "vk_platform.h" or "vulkan_core.h" or "vulkan_win32.h"
                or "vulkan_xlib.h" or "vulkan_wayland.h")
            .Select(static (file, token) => (Name: Path.GetFileName(file.Path), Text: file.GetText(token)?.ToString()))
            .Collect();
        var surface = context.AnalyzerConfigOptionsProvider.Select(static (options, _) =>
            options.GlobalOptions.TryGetValue("build_property.VulkanWin32Surface", out var value) ? value : null);
        var inputs = files.Combine(surface).Combine(ClangParser.PackageRoot(context));
        context.RegisterSourceOutput(inputs, static (output, input) => {
            try {
                var ((texts, surface), packageRoot) = input;
                var win32 = string.IsNullOrWhiteSpace(surface) || bool.Parse(surface);
                var headers = texts.ToDictionary(f => f.Name, f => f.Text);
                var source = HeaderInputs.Compose(headers, win32);
                ClangParser.Initialize(packageRoot);
                var data = HeaderReader.Read(source, output.CancellationToken);
                var encoding = new UTF8Encoding(false);
                foreach (var file in BindingWriter.Write(data, win32))
                    output.AddSource(file.Key, SourceText.From(file.Value, encoding));
            }
            catch (Exception error) when (error is not OperationCanceledException) {
                output.ReportDiagnostic(Diagnostic.Create(s_GenerationFailed, Location.None, error.Message));
            }
        });
    }
}
