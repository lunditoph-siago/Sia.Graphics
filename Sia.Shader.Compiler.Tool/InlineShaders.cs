using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Sia.Shader.Compiler.Diagnostics;

namespace Sia.Shader.Compiler.Tool;

// Host methods can already refer to the bindings we are about to generate.
// Bind against the whole application, but emit only the shader declarations.
internal sealed class InlineShaders
{
    private readonly Dictionary<string, FileLinePositionSpan> _locations = [];
    private readonly Dictionary<(string Method, IntrinsicKind Operation, string? Element), FileLinePositionSpan> _atomicSites = [];
    private readonly HashSet<MemberDeclarationSyntax> _members = [];
    private readonly HashSet<ISymbol> _interfaces = new(SymbolEqualityComparer.Default);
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
        var storage = compilation.GetTypeByMetadataName(typeof(StorageBuffer<>).FullName!);
        var intrinsic = storage?.ContainingAssembly.GetTypeByMetadataName(typeof(IntrinsicAttribute).FullName!);
        foreach (var method in candidates) {
            if (models[method.SyntaxTree].GetDeclaredSymbol(method, cancellation) is not { } symbol
                || !symbol.GetAttributes().Any(a => attributes.Contains(a.AttributeClass))) continue;
            _locations[$"{symbol.ContainingType}.{symbol.Name}"] = method.Identifier.GetLocation().GetMappedLineSpan();
            Include(method);
        }
        if (_members.Count == 0) return null;

        void Reference(ISymbol symbol)
        {
            if (symbol is INamedTypeSymbol { TypeKind: TypeKind.Interface }) _interfaces.Add(symbol.OriginalDefinition);
            foreach (var reference in symbol.OriginalDefinition.DeclaringSyntaxReferences) {
                if (reference.GetSyntax(cancellation).FirstAncestorOrSelf<MemberDeclarationSyntax>() is { } member)
                    Include(member);
            }
        }

        // Keep the original call location, but diagnose only when the selected entry actually
        // reaches this operation. An open helper's element type is known only after instantiation.
        void RecordAtomic(SemanticModel model, IMethodSymbol operation, InvocationExpressionSyntax invocation)
        {
            if (!SymbolEqualityComparer.Default.Equals(operation.ContainingType.OriginalDefinition, storage)
                || operation.ContainingType.TypeArguments is not [var element]
                || element.SpecialType is SpecialType.System_Int32 or SpecialType.System_UInt32
                || model.GetEnclosingSymbol(invocation.SpanStart, cancellation) is not IMethodSymbol caller) return;
            foreach (var attribute in operation.GetAttributes()) {
                if (!SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, intrinsic)
                    || attribute.ConstructorArguments is not [{ Value: int kind }]
                    || (IntrinsicKind)kind is not (IntrinsicKind.AtomicAdd or IntrinsicKind.AtomicExchange)) continue;
                if (invocation.FirstAncestorOrSelf<StatementSyntax>() is { } statement
                    && model.AnalyzeControlFlow(statement)?.StartPointIsReachable == false) return;
                var method = $"{MetadataName(caller.ContainingType)}.{caller.MetadataName}";
                var key = AtomicElementRule.CallerKey(method, caller.Arity, caller.Parameters.Select(static p =>
                    TypeKey(p.Type) + (p.RefKind == RefKind.None ? "" : "&")));
                var type = element is ITypeParameterSymbol ? null : TypeKey(element);
                _atomicSites.TryAdd((key, (IntrinsicKind)kind, type), invocation.GetLocation().GetMappedLineSpan());
            }
        }

        var structs = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        while (_pending.TryDequeue(out var declaration)) {
            cancellation.ThrowIfCancellationRequested();
            var model = models[declaration.SyntaxTree];
            // Even unread fields, including property backing fields, affect layout.
            if (declaration is StructDeclarationSyntax or RecordDeclarationSyntax or EnumDeclarationSyntax
                && model.GetDeclaredSymbol(declaration, cancellation) is INamedTypeSymbol type) {
                if (!type.Interfaces.IsEmpty && type.TypeKind == TypeKind.Struct) structs.Add(type);
                foreach (var field in type.GetMembers().OfType<IFieldSymbol>()) {
                    if (!field.IsStatic || type.TypeKind == TypeKind.Enum) Reference(field.AssociatedSymbol ?? field);
                }
            }
            if (declaration is PropertyDeclarationSyntax { ExplicitInterfaceSpecifier: not null } implementation
                && model.GetDeclaredSymbol(implementation, cancellation) is { } propertySymbol) {
                foreach (var contract in propertySymbol.ExplicitInterfaceImplementations) Reference(contract);
            }
            // Look at a type's header independently of its CPU-only members.
            foreach (var node in declaration.DescendantNodes(n =>
                n == declaration || n is not MemberDeclarationSyntax && !StructBases(n))) {
                if (node is not (SimpleNameSyntax or BaseObjectCreationExpressionSyntax or ElementAccessExpressionSyntax
                    or BinaryExpressionSyntax or PrefixUnaryExpressionSyntax or PostfixUnaryExpressionSyntax
                    or CastExpressionSyntax or AttributeSyntax or ConstructorInitializerSyntax)) continue;
                var symbol = model.GetSymbolInfo(node, cancellation).Symbol;
                if (symbol is IMethodSymbol { Name: "AtomicAdd" or "AtomicExchange" } operation
                    && node.Parent is MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax invocation })
                    RecordAtomic(model, operation, invocation);
                if (symbol is IMethodSymbol { ReducedFrom: { } extension }) symbol = extension;
                if (symbol is not (IMethodSymbol or IFieldSymbol or IPropertySymbol or INamedTypeSymbol)) continue;
                Reference(symbol);
            }
            // A constraint can be discovered after the struct. Include its required implementations
            // before pruning so a retained interface never loses an implicit or explicit member.
            if (_pending.Count != 0 || _interfaces.Count == 0) continue;
            foreach (var value in structs) {
                foreach (var direct in value.Interfaces) {
                    if (!_interfaces.Contains(direct.OriginalDefinition) &&
                        !direct.AllInterfaces.Any(parent => _interfaces.Contains(parent.OriginalDefinition))) continue;
                    Reference(direct);
                    foreach (var parent in direct.AllInterfaces) Reference(parent);
                }
                foreach (var contract in value.AllInterfaces) {
                    if (!_interfaces.Contains(contract.OriginalDefinition)) continue;
                    foreach (var member in contract.GetMembers()) {
                        if (!member.IsAbstract || value.FindImplementationForInterfaceMember(member) is not { } target)
                            continue;
                        Reference(member);
                        Reference(target);
                    }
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
    }

    private static bool StructBases(SyntaxNode node) => node is BaseListSyntax { Parent: TypeDeclarationSyntax owner }
        && (owner is StructDeclarationSyntax || owner.IsKind(SyntaxKind.RecordStructDeclaration));

    private SyntaxTree Project(SemanticModel model)
    {
        var tree = model.SyntaxTree;
        var root = tree.GetCompilationUnitRoot();
        bool Unused(BaseTypeSyntax entry) => model.GetTypeInfo(entry.Type).Type is not { } type
            || !_interfaces.Contains(type.OriginalDefinition);
        bool Drop(SyntaxNode node)
        {
            // Only static members of a host class participate. Its CPU interfaces
            // would require the instance methods removed from the projection.
            if (node is BaseListSyntax { Parent: ClassDeclarationSyntax }) return true;
            // Keep interfaces used by shader code (e.g. generic constraints), not CPU-only contracts.
            if (node is BaseListSyntax bases && StructBases(bases)) return bases.Types.All(Unused);
            if (node is BaseTypeSyntax entry) return Unused(entry);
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
                || n is TypeDeclarationSyntax type && _members.Contains(type)
                || n is BaseListSyntax bases && StructBases(bases) && !bases.Types.All(Unused))
            .Where(Drop).Concat<SyntaxNode>(root.AttributeLists);
        var source = root.RemoveNodes(removals, SyntaxRemoveOptions.KeepUnbalancedDirectives)!;
        return tree.WithRootAndOptions(source, tree.Options);
    }

    private static void Check(IEnumerable<Diagnostic> diagnostics)
    {
        var errors = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        if (errors.Length != 0) throw new InvalidDataException(string.Join(Environment.NewLine, errors.Select(e => e.ToString())));
    }

    private static string MetadataName(ITypeSymbol type)
        => type.ContainingType is { } owner ? $"{MetadataName(owner)}+{type.MetadataName}"
            : type.ContainingNamespace.IsGlobalNamespace ? type.MetadataName
            : $"{type.ContainingNamespace}.{type.MetadataName}";

    // Match KernelType.Key in an open metadata signature.
    private static string TypeKey(ITypeSymbol type) => type switch {
        ITypeParameterSymbol p => (p.TypeParameterKind == TypeParameterKind.Method ? "!!" : "!") + p.Ordinal,
        IArrayTypeSymbol array => $"System.Array<{TypeKey(array.ElementType)}>",
        INamedTypeSymbol { Arity: > 0 } named =>
            $"{MetadataName(named)}<{string.Join(",", named.TypeArguments.Select(TypeKey))}>",
        _ => MetadataName(type)
    };

    public string Describe(ShaderCompilationException error)
    {
        static string At(FileLinePositionSpan span, CompilationDiagnostic diagnostic) =>
            $"{span.Path}({span.StartLinePosition.Line + 1},{span.StartLinePosition.Character + 1}): error {diagnostic.Id}: {diagnostic.Message}";

        if (error.Atomic is { } atomic && error.Diagnostics is [var diagnostic]) {
            return _atomicSites.TryGetValue((atomic.CallerKey, atomic.Operation, atomic.Element), out var site)
                || _atomicSites.TryGetValue((atomic.CallerKey, atomic.Operation, null), out site)
                ? At(site, diagnostic) : error.Message;
        }
        return string.Join(Environment.NewLine, error.Diagnostics.Select(d =>
            _locations.TryGetValue(d.Method, out var span) ? At(span, d) : d.ToString()));
    }
}
