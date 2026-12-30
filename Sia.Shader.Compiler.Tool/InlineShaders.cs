using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Sia.Shader.Compiler.Diagnostics;
using Sia.Shader.Compiler.IL;
using Sia.Shader.Compiler.Metadata;

namespace Sia.Shader.Compiler.Tool;

internal sealed class InlineShaders
{
    private readonly Dictionary<string, FileLinePositionSpan> _locations = [];
    private readonly Dictionary<(string Method, IntrinsicKind Operation), List<(string Element, FileLinePositionSpan Span)>> _atomicSites = [];
    private readonly HashSet<MemberDeclarationSyntax> _members = [];
    private readonly Dictionary<INamedTypeSymbol, HashSet<INamedTypeSymbol>> _interfaces = new(SymbolEqualityComparer.Default);
    private readonly Queue<MemberDeclarationSyntax> _pending = [];
    private readonly CSharpCommandLineArguments _args;
    private readonly string[] _texts;
    private readonly SyntaxTree?[] _trees;
    private readonly string? _key;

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
        if (_key == null || inputs.Key != _key || inputs.Sources.Length != _texts.Length) return false;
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
            foreach (var reference in symbol.OriginalDefinition.DeclaringSyntaxReferences) {
                if (reference.GetSyntax(cancellation).FirstAncestorOrSelf<MemberDeclarationSyntax>() is { } member)
                    Include(member);
            }
        }

        void RequireInterface(INamedTypeSymbol value, INamedTypeSymbol constraint)
        {
            var owner = value.OriginalDefinition;
            for (var i = 0; i < value.Interfaces.Length; i++) {
                var direct = value.Interfaces[i];
                if (!SymbolEqualityComparer.Default.Equals(direct, constraint)
                    && !direct.AllInterfaces.Contains(constraint, SymbolEqualityComparer.Default)) continue;
                if (!_interfaces.TryGetValue(owner, out var retained))
                    _interfaces.Add(owner, retained = new(SymbolEqualityComparer.Default));
                var declaration = owner.Interfaces[i];
                if (!retained.Add(declaration)) continue;
                Implement(declaration);
                foreach (var parent in declaration.AllInterfaces) Implement(parent);
            }

            void Implement(INamedTypeSymbol contract)
            {
                Reference(contract);
                foreach (var member in contract.GetMembers()) {
                    if (!member.IsAbstract || owner.FindImplementationForInterfaceMember(member) is not { } target) continue;
                    Reference(member);
                    Reference(target);
                }
            }
        }

        void RequireConstraints(ImmutableArray<ITypeParameterSymbol> parameters, ImmutableArray<ITypeSymbol> arguments)
        {
            for (var i = 0; i < parameters.Length; i++) {
                if (arguments[i] is not INamedTypeSymbol { TypeKind: TypeKind.Struct } value
                    || value.DeclaringSyntaxReferences.IsEmpty) continue;
                foreach (var constraint in parameters[i].ConstraintTypes) {
                    if (Substitute(constraint) is INamedTypeSymbol { TypeKind: TypeKind.Interface } contract)
                        RequireInterface(value, contract);
                }
            }

            ITypeSymbol Substitute(ITypeSymbol type) => type switch {
                ITypeParameterSymbol p when parameters.Contains(p, SymbolEqualityComparer.Default) => arguments[p.Ordinal],
                INamedTypeSymbol { Arity: > 0 } t => t.ConstructedFrom.Construct(t.TypeArguments.Select(Substitute).ToArray()),
                _ => type
            };
        }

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
                var key = AtomicCallerKey(method, caller.Arity, caller.Parameters.Select(static p =>
                    TypeKey(p.Type) + (p.RefKind == RefKind.None ? "" : "&")));
                if (!_atomicSites.TryGetValue((key, (IntrinsicKind)kind), out var sites))
                    _atomicSites.Add((key, (IntrinsicKind)kind), sites = []);
                sites.Add((TypeKey(element), invocation.GetLocation().GetMappedLineSpan()));
            }
        }

        while (_pending.TryDequeue(out var declaration)) {
            cancellation.ThrowIfCancellationRequested();
            var model = models[declaration.SyntaxTree];
            // Unread fields still affect layout.
            if (declaration is StructDeclarationSyntax or RecordDeclarationSyntax or EnumDeclarationSyntax
                && model.GetDeclaredSymbol(declaration, cancellation) is INamedTypeSymbol type) {
                foreach (var field in type.GetMembers().OfType<IFieldSymbol>()) {
                    if (!field.IsStatic || type.TypeKind == TypeKind.Enum) Reference(field.AssociatedSymbol ?? field);
                }
            }
            if (declaration is PropertyDeclarationSyntax { ExplicitInterfaceSpecifier: not null } implementation
                && model.GetDeclaredSymbol(implementation, cancellation) is { } propertySymbol) {
                foreach (var contract in propertySymbol.ExplicitInterfaceImplementations)
                    RequireInterface(propertySymbol.ContainingType, contract.ContainingType);
            }
            foreach (var node in declaration.DescendantNodes(n =>
                n == declaration || n is not MemberDeclarationSyntax && !StructBases(n))) {
                if (node is not (SimpleNameSyntax or BaseObjectCreationExpressionSyntax or ElementAccessExpressionSyntax
                    or BinaryExpressionSyntax or PrefixUnaryExpressionSyntax or PostfixUnaryExpressionSyntax
                    or CastExpressionSyntax or AttributeSyntax or ConstructorInitializerSyntax)) continue;
                var symbol = model.GetSymbolInfo(node, cancellation).Symbol;
                if (symbol is IMethodSymbol { IsGenericMethod: true } method)
                    RequireConstraints(method.TypeParameters, method.TypeArguments);
                if (symbol is INamedTypeSymbol { Arity: > 0 } generic)
                    RequireConstraints(generic.TypeParameters, generic.TypeArguments);
                if (symbol is IMethodSymbol { Name: "AtomicAdd" or "AtomicExchange" } operation
                    && node.Parent is MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax invocation })
                    RecordAtomic(model, operation, invocation);
                if (symbol is IMethodSymbol { ReducedFrom: { } extension }) symbol = extension;
                if (symbol is not (IMethodSymbol or IFieldSymbol or IPropertySymbol or INamedTypeSymbol)) continue;
                Reference(symbol);
            }
        }

        var projected = compilation.RemoveAllSyntaxTrees().AddSyntaxTrees(trees.Select(tree => Project(models[tree])));
        using var image = new MemoryStream();
        var result = projected.Emit(image, cancellationToken: cancellation);
        if (!result.Success) {
            foreach (var member in _members.Where(m => m is not BaseTypeDeclarationSyntax))
                Check(models[member.SyntaxTree].GetDiagnostics(member.Span, cancellation));
            Check(result.Diagnostics);
        }
        if (_key != null && !trees.Any(static tree => tree.GetRoot().ContainsDiagnostics))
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
        bool Unused(BaseTypeSyntax entry) => model.GetDeclaredSymbol((TypeDeclarationSyntax)entry.Parent!.Parent!) is not { } owner
            || !_interfaces.TryGetValue(owner, out var retained)
            || model.GetTypeInfo(entry.Type).Type is not INamedTypeSymbol type || !retained.Contains(type);
        bool Drop(SyntaxNode node)
        {
            if (node is BaseListSyntax { Parent: ClassDeclarationSyntax }) return true;
            if (node is BaseListSyntax bases && StructBases(bases)) return bases.Types.All(Unused);
            if (node is BaseTypeSyntax entry) return Unused(entry);
            if (node is UsingDirectiveSyntax { Name: { } name }) {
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

    private static string TypeKey(ITypeSymbol type) => type switch {
        ITypeParameterSymbol p => (p.TypeParameterKind == TypeParameterKind.Method ? "!!" : "!") + p.Ordinal,
        IArrayTypeSymbol array => $"System.Array<{TypeKey(array.ElementType)}>",
        INamedTypeSymbol { Arity: > 0 } named =>
            $"{MetadataName(named)}<{string.Join(",", named.TypeArguments.Select(TypeKey))}>",
        _ => MetadataName(type)
    };

    private static string AtomicCallerKey(string method, int arity, IEnumerable<string> parameters)
        => $"{method}`{arity}({string.Join(",", parameters)})";

    private static string? GetAtomicElementAtOffset(byte[] assembly, string method, int offset)
    {
        using var pe = new PEReader(new MemoryStream(assembly, writable: false));
        var reader = pe.GetMetadataReader();
        var name = method[(method.LastIndexOf('.') + 1)..];
        var matches = reader.MethodDefinitions.Select(reader.GetMethodDefinition)
            .Where(m => reader.StringComparer.Equals(m.Name, name) &&
                KernelType.Decode(reader, MetadataTokens.GetToken(m.GetDeclaringType())).Name + "." + name == method)
            .Take(2).ToArray();
        if (matches is not [var caller] || caller.RelativeVirtualAddress == 0
            || pe.GetMethodBody(caller.RelativeVirtualAddress).GetILBytes() is not { } body) return null;
        var call = CilInstructionDecoder.Decode(body).FirstOrDefault(i => i.Offset == offset);
        if (call?.OpCode.Name is not ("call" or "callvirt")) return null;
        var token = MetadataTokens.EntityHandle(call.Operand.GetInt32(offset));
        if (token.Kind != HandleKind.MemberReference) return null;
        var owner = reader.GetMemberReference((MemberReferenceHandle)token).Parent;
        return KernelType.Decode(reader, MetadataTokens.GetToken(owner)).ElementType?.Name;
    }

    public string Describe(ShaderCompilationException error, byte[] assembly)
    {
        static string At(FileLinePositionSpan span, CompilationDiagnostic diagnostic) =>
            $"{span.Path}({span.StartLinePosition.Line + 1},{span.StartLinePosition.Character + 1}): error {diagnostic.Id}: {diagnostic.Message}";

        if (error.Diagnostics is [var diagnostic] && diagnostic.Atomic is { } atomic) {
            var key = AtomicCallerKey(diagnostic.Method, atomic.CallerArity, atomic.ParameterTypes);
            if (!_atomicSites.TryGetValue((key, atomic.Operation), out var sites)) return error.Message;
            var matches = sites.Where(s => s.Element == atomic.Element || s.Element.StartsWith('!')).ToArray();
            if (matches.Length > 1 && diagnostic.IlOffset is int at) {
                var element = GetAtomicElementAtOffset(assembly, diagnostic.Method, at);
                matches = matches.Where(s => s.Element == element).ToArray();
            }
            return matches is [var match] ? At(match.Span, diagnostic) : error.Message;
        }
        return string.Join(Environment.NewLine, error.Diagnostics.Select(d =>
            _locations.TryGetValue(d.Method, out var span) ? At(span, d) : d.ToString()));
    }
}
