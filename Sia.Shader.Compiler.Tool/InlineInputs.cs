using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Sia.Shader.Compiler.Tool;

internal sealed record InlineInputs(string Key, InlineInputs.Source[] Sources)
{
    public sealed record Source(string Text, string Declarations, int[] Ignored);

    public static string? KeyFor(BuildRequest request, CSharpCommandLineArguments args)
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        writer.Write(typeof(Compilation).Module.ModuleVersionId.ToByteArray());
        writer.Write(typeof(CSharpCompilation).Module.ModuleVersionId.ToByteArray());
        writer.Write(Environment.CurrentDirectory);
        if (!WriteResponses(writer, request.Sources!)) return null;
        writer.Write((int)args.ParseOptions.LanguageVersion);
        writer.Write((int)args.CompilationOptions.OptimizationLevel);
        writer.Write(args.CompilationOptions.CheckOverflow);
        writer.Write(args.CompilationOptions.AllowUnsafe);
        writer.Write(args.ParseOptions.PreprocessorSymbolNames.Count());
        foreach (var symbol in args.ParseOptions.PreprocessorSymbolNames) writer.Write(symbol);
        writer.Write(args.SourceFiles.Length);
        foreach (var file in args.SourceFiles) writer.Write(file.Path);
        writer.Write(request.Entry ?? "");
        writer.Write(request.Renders.Count);
        foreach (var (name, vertex, fragment) in request.Renders) {
            writer.Write(name);
            writer.Write(vertex);
            writer.Write(fragment);
        }
        writer.Write(args.MetadataReferences.Length);
        foreach (var reference in args.MetadataReferences) {
            writer.Write(reference.Reference);
            writer.Write(ShaderCache.Hash(reference.Reference));
            writer.Write((int)reference.Properties.Kind);
            writer.Write(reference.Properties.EmbedInteropTypes);
            writer.Write(reference.Properties.Aliases.Length);
            foreach (var alias in reference.Properties.Aliases) writer.Write(alias);
        }
        return Convert.ToHexString(SHA256.HashData(buffer.GetBuffer().AsSpan(0, (int)buffer.Length)));
    }

    private static bool WriteResponses(BinaryWriter writer, string root)
    {
        var pending = new Stack<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        pending.Push(Path.GetFullPath(root));
        while (pending.TryPop(out var path)) {
            if (!seen.Add(path)) continue;
            if (!File.Exists(path)) return false;
            var text = File.ReadAllText(path);
            writer.Write(path);
            writer.Write(Hash(text));
            if (!text.Contains('@')) continue;
            using var lines = new StringReader(text);
            while (lines.ReadLine() is { } line) {
                foreach (var argument in CommandLineParser.SplitCommandLineIntoArguments(line, removeHashComments: true)) {
                    var value = argument.Trim('"');
                    if (!value.StartsWith('@')) continue;
                    var nested = value[1..].Trim('"');
                    if (nested.Length == 0 || nested.Contains('"')) return false;
                    pending.Push(Path.GetFullPath(nested));
                }
            }
        }
        return true;
    }

    public static string Hash(string text)
        => Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(text.AsSpan())));

    public static Source Capture(string text, SyntaxTree tree, HashSet<MemberDeclarationSyntax> members)
    {
        var bodies = Bodies(tree);
        var ignored = bodies.Index().Where(pair => Ignore(pair.Item.Member))
            .Select(pair => pair.Index).ToArray();
        return new(Hash(text), Declarations(text, bodies, ignored), ignored);

        bool Ignore(MemberDeclarationSyntax member) => !members.Contains(member)
            && !(member is PropertyDeclarationSyntax { Parent: TypeDeclarationSyntax owner }
                && owner is StructDeclarationSyntax or RecordDeclarationSyntax && members.Contains(owner));
    }

    public static bool Matches(Source previous, string text, SyntaxTree tree)
        => previous.Ignored.Length != 0 && !tree.GetRoot().ContainsDiagnostics
            && previous.Declarations == Declarations(text, Bodies(tree), previous.Ignored);

    private static List<(MemberDeclarationSyntax Member, SyntaxNode Body)> Bodies(SyntaxTree tree)
    {
        var bodies = new List<(MemberDeclarationSyntax, SyntaxNode)>();
        foreach (var node in tree.GetRoot().DescendantNodes(static n =>
            n is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax or TypeDeclarationSyntax)) {
            if (node is BaseMethodDeclarationSyntax method)
                Add(method, (SyntaxNode?)method.Body ?? method.ExpressionBody);
            if (node is PropertyDeclarationSyntax property)
                Add(property, property.ExpressionBody);
            if (node is BasePropertyDeclarationSyntax { AccessorList: { } list } owner) {
                foreach (var accessor in list.Accessors)
                    Add(owner, (SyntaxNode?)accessor.Body ?? accessor.ExpressionBody);
            }
        }
        return bodies;

        void Add(MemberDeclarationSyntax member, SyntaxNode? body)
        {
            if (body is { ContainsDirectives: false }) bodies.Add((member, body));
        }
    }

    private static string Declarations(string text, List<(MemberDeclarationSyntax Member, SyntaxNode Body)> bodies, int[] ignored)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var start = 0;
        foreach (var index in ignored) {
            if ((uint)index >= bodies.Count) return "";
            var body = bodies[index].Body;
            var length = body.SpanStart - start;
            hash.AppendData(MemoryMarshal.AsBytes(new ReadOnlySpan<int>(in length)));
            hash.AppendData(MemoryMarshal.AsBytes(text.AsSpan(start, length)));
            start = body.Span.End;
        }
        hash.AppendData(MemoryMarshal.AsBytes(text.AsSpan(start)));
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
