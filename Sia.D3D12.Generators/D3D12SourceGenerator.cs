using System.Collections.Immutable;
using System.Text;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Sia.D3D12.Generators;

[Generator(LanguageNames.CSharp)]
public sealed class D3D12SourceGenerator : IIncrementalGenerator
{
    private static readonly Encoding s_Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly DiagnosticDescriptor s_GenerationFailed = new(
        "SIAD3D12001", "D3D12 binding generation failed", "{0}", "Sia.D3D12.Generators",
        DiagnosticSeverity.Error, isEnabledByDefault: true);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var files = context.AdditionalTextsProvider
            .Where(static file => Path.GetFileName(file.Path) is "Bindings.json" or
                "Unknwn.h" or "d3d12.h" or "d3dcommon.h" or "dxgiformat.h" or
                "dxgi.h" or "dxgi1_2.h" or "dxgi1_3.h" or "dxgi1_4.h" or "dxgi1_5.h" or
                "dxgicommon.h" or "dxgitype.h" or "sal.h" or "concurrencysal.h")
            .Collect();
        context.RegisterSourceOutput(files.Combine(ClangParser.PackageRoot(context)),
            static (output, input) => Generate(output, input.Left, input.Right));
    }

    private static void Generate(SourceProductionContext output, ImmutableArray<AdditionalText> files, string packageRoot)
    {
        try {
            var inputs = files.ToDictionary(file => Path.GetFileName(file.Path));
            var manifest = inputs["Bindings.json"];
            var selection = Selection.Parse(Read(manifest));
            inputs.Remove("Bindings.json");
            var directory = Path.Combine(Path.GetDirectoryName(manifest.Path)!, "D3D12");
            var headers = inputs.ToDictionary(pair => Path.Combine(directory, pair.Key), pair => Read(pair.Value));
            ClangParser.Initialize(packageRoot);
            var declarations = SdkHeaders.Parse(selection, directory, headers);
            output.CancellationToken.ThrowIfCancellationRequested();
            foreach (var file in BindingWriter.Write(declarations))
                output.AddSource(file.Key, SourceText.From(file.Value.Replace("\r\n", "\n"), s_Utf8));
        }
        catch (Exception error) when (error is not OperationCanceledException) {
            output.ReportDiagnostic(Diagnostic.Create(s_GenerationFailed, Location.None, error.GetBaseException().Message));
        }

        string Read(AdditionalText file)
            => file.GetText(output.CancellationToken)?.ToString()
                ?? throw new InvalidDataException($"Unable to read '{file.Path}'.");
    }
}
