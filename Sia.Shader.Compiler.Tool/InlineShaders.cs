using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Sia.Shader.Compiler.Tool;

// Host methods can already refer to the bindings we are about to generate.
// Bind against the whole application, but emit only the shader declarations.
internal sealed class InlineShaders
{
    private readonly Dictionary<string, FileLinePositionSpan> _locations = [];
    private readonly HashSet<MemberDeclarationSyntax> _members = [];
    private readonly Queue<MemberDeclarationSyntax> _pending = [];
    private readonly CSharpCommandLineArguments _args;
    private readonly string[] _texts;
    private readonly SyntaxTree?[] _trees;
    private readonly string _key;

    public InlineShaders(BuildRequest request)
    {
        _args = CSharpCommandLineParser.Default.Parse(["@" + request.Sources], Environment.CurrentDirectory, null);
        Check(_args.Errors);
        _key = InlineInputs.KeyFor(request, _args);
        _texts = _args.SourceFiles.Select(static file => File.ReadAllText(file.Path)).ToArray();
        _trees = new SyntaxTree?[_texts.Length];
    }

    private SyntaxTree Parse(int index, CancellationToken cancellation)
        => _trees[index] ??= CSharpSyntaxTree.ParseText(_texts[index], _args.ParseOptions,
            _args.SourceFiles[index].Path, cancellationToken: cancellation);

    public bool Matches(InlineInputs inputs, CancellationToken cancellation)
    {
        if (inputs.Key != _key || inputs.Sources.Length != _texts.Length) return false;
        for (var i = 0; i < _texts.Length; i++) {
            cancellation.ThrowIfCancellationRequested();
            var source = inputs.Sources[i];
            if (source.Text == InlineInputs.Hash(_texts[i])) continue;
            if (!InlineInputs.Matches(source, _texts[i], Parse(i, cancellation))) return false;
        }
        return true;
    }

    public InlineInputs? Inputs { get; private set; }

    public byte[]? Emit(CancellationToken cancellation)
    {
        var trees = _texts.Index().Select(pair => Parse(pair.Index, cancellation)).ToArray();
        var candidates = trees.SelectMany(tree => tree.GetRoot(cancellation).DescendantNodes(
                node => node is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax or TypeDeclarationSyntax))
            .OfType<MethodDeclarationSyntax>().Where(method => method.AttributeLists.Count != 0).ToArray();
        if (candidates.Length == 0) return null;

        var references = _args.MetadataReferences.Select(reference =>
            MetadataReference.CreateFromFile(reference.Reference, reference.Properties));
        var compilation = CSharpCompilation.Create("Sia.Inline", trees, references, _args.CompilationOptions);
        var attributes = new[] { typeof(ComputeShaderAttribute), typeof(VertexShaderAttribute), typeof(FragmentShaderAttribute) }
            .Select(type => compilation.GetTypeByMetadataName(type.FullName!))
            .OfType<INamedTypeSymbol>().ToHashSet(SymbolEqualityComparer.Default);
        var models = trees.ToDictionary(tree => tree, tree => compilation.GetSemanticModel(tree));
        foreach (var method in candidates) {
            if (models[method.SyntaxTree].GetDeclaredSymbol(method, cancellation) is not { } symbol
                || !symbol.GetAttributes().Any(a => attributes.Contains(a.AttributeClass))) continue;
            _locations[$"{symbol.ContainingType}.{symbol.Name}"] = method.Identifier.GetLocation().GetMappedLineSpan();
            Include(method);
        }
        if (_members.Count == 0) return null;

        while (_pending.TryDequeue(out var declaration)) {
            cancellation.ThrowIfCancellationRequested();
            var model = models[declaration.SyntaxTree];
            // Look at a type's header independently of its CPU-only members.
            foreach (var node in declaration.DescendantNodes(n => n == declaration || n is not MemberDeclarationSyntax)) {
                if (node is not (SimpleNameSyntax or BaseObjectCreationExpressionSyntax or ElementAccessExpressionSyntax
                    or BinaryExpressionSyntax or PrefixUnaryExpressionSyntax or PostfixUnaryExpressionSyntax
                    or CastExpressionSyntax or AttributeSyntax or ConstructorInitializerSyntax)) continue;
                var symbol = model.GetSymbolInfo(node, cancellation).Symbol;
                if (symbol is IMethodSymbol { ReducedFrom: { } extension }) symbol = extension;
                if (symbol is not (IMethodSymbol or IFieldSymbol or IPropertySymbol or INamedTypeSymbol)) continue;
                foreach (var reference in symbol.OriginalDefinition.DeclaringSyntaxReferences) {
                    if (reference.GetSyntax(cancellation).FirstAncestorOrSelf<MemberDeclarationSyntax>() is { } member)
                        Include(member);
                }
            }
        }

        var projected = compilation.RemoveAllSyntaxTrees().AddSyntaxTrees(trees.Select(tree => Project(models[tree])));
        using var image = new MemoryStream();
        var result = projected.Emit(image, cancellationToken: cancellation);
        if (!result.Success) {
            // Prefer the original span to positions in a pruned tree.
            foreach (var member in _members.Where(m => m is not BaseTypeDeclarationSyntax))
                Check(models[member.SyntaxTree].GetDiagnostics(member.Span, cancellation));
            Check(result.Diagnostics);
        }
        if (!trees.Any(static tree => tree.GetRoot().ContainsDiagnostics))
            Inputs = new(_key, trees.Select((tree, i) => InlineInputs.Capture(_texts[i], tree, _members)).ToArray());
        return image.ToArray();
    }

    private void Include(MemberDeclarationSyntax member)
    {
        if (!_members.Add(member)) return;
        _pending.Enqueue(member);
        if (member.Parent is TypeDeclarationSyntax owner) Include(owner);
        if (member is EnumMemberDeclarationSyntax { Parent: EnumDeclarationSyntax enumeration }) Include(enumeration);
        // Even unread instance fields contribute to offsets and buffer stride.
        if (member is StructDeclarationSyntax or RecordDeclarationSyntax or EnumDeclarationSyntax) {
            foreach (var child in member.ChildNodes().OfType<MemberDeclarationSyntax>()) {
                if (child is (FieldDeclarationSyntax or PropertyDeclarationSyntax or EnumMemberDeclarationSyntax)
                    && !child.Modifiers.Any(SyntaxKind.StaticKeyword)) Include(child);
            }
        }
    }

    private SyntaxTree Project(SemanticModel model)
    {
        var tree = model.SyntaxTree;
        var root = tree.GetCompilationUnitRoot();
        bool Drop(SyntaxNode node)
        {
            // Only static members of a host class participate. Its CPU interfaces
            // would require the instance methods removed from the projection.
            if (node is BaseListSyntax { Parent: ClassDeclarationSyntax }) return true;
            if (node is UsingDirectiveSyntax { Name: { } name }) {
                // A host-only alias or static import may name a type excluded from this image.
                var target = model.GetSymbolInfo(name).Symbol;
                return target is null or IErrorTypeSymbol || target is INamedTypeSymbol type
                    && !type.DeclaringSyntaxReferences.IsEmpty
                    && !type.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is MemberDeclarationSyntax m && _members.Contains(m));
            }
            return node is MemberDeclarationSyntax member and not BaseNamespaceDeclarationSyntax && !_members.Contains(member);
        }
        var removals = root.DescendantNodes(n => n is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax
                || n is TypeDeclarationSyntax type && _members.Contains(type))
            .Where(Drop).Concat<SyntaxNode>(root.AttributeLists);
        var source = root.RemoveNodes(removals, SyntaxRemoveOptions.KeepUnbalancedDirectives)!;
        return tree.WithRootAndOptions(source, tree.Options);
    }

    private static void Check(IEnumerable<Diagnostic> diagnostics)
    {
        var errors = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        if (errors.Length != 0) throw new InvalidDataException(string.Join(Environment.NewLine, errors.Select(e => e.ToString())));
    }

    public string Describe(ShaderCompilationException error)
        => string.Join(Environment.NewLine, error.Diagnostics.Select(d =>
            _locations.TryGetValue(d.Method, out var span)
                ? $"{span.Path}({span.StartLinePosition.Line + 1},{span.StartLinePosition.Character + 1}): error {d.Id}: {d.Message}"
                : d.ToString()));
}
