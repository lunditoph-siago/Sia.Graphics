using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Sia.Shader.Compiler.Tool;

// A successful projection identifies the bodies that can be ignored on the next
// build. Keep declarations from every file, including overloads the binder did
// not choose, since a signature change can affect an unchanged call site.
internal sealed record InlineInputs(string Key, InlineInputs.Source[] Sources)
{
    internal sealed record Source(string Text, string Declarations, int[] Ignored);

    internal static string KeyFor(BuildRequest request, CSharpCommandLineArguments args)
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        writer.Write(typeof(Compilation).Module.ModuleVersionId.ToByteArray());
        writer.Write(typeof(CSharpCompilation).Module.ModuleVersionId.ToByteArray());
        writer.Write(Environment.CurrentDirectory);
        writer.Write(ShaderCache.Hash(request.Sources!));
        writer.Write(request.Entry ?? "");
        writer.Write(request.Renders.Count);
        foreach (var (name, vertex, fragment) in request.Renders) {
            writer.Write(name);
            writer.Write(vertex);
            writer.Write(fragment);
        }
        foreach (var reference in args.MetadataReferences) {
            writer.Write(reference.Reference);
            writer.Write(ShaderCache.Hash(reference.Reference));
        }
        return Convert.ToHexString(SHA256.HashData(buffer.GetBuffer().AsSpan(0, (int)buffer.Length)));
    }

    internal static string Hash(string text)
        => Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(text.AsSpan())));

    internal static Source Capture(string text, SyntaxTree tree, HashSet<MemberDeclarationSyntax> members)
    {
        var bodies = Bodies(tree);
        var ignored = bodies.Index().Where(pair => Ignore(pair.Item.Member))
            .Select(pair => pair.Index).ToArray();
        return new(Hash(text), Declarations(text, bodies, ignored), ignored);

        // Adding 'field' in a previously computed property changes its owner's ABI.
        bool Ignore(MemberDeclarationSyntax member) => !members.Contains(member)
            && !(member is PropertyDeclarationSyntax { Parent: TypeDeclarationSyntax owner }
                && owner is StructDeclarationSyntax or RecordDeclarationSyntax && members.Contains(owner));
    }

    internal static bool Matches(Source previous, string text, SyntaxTree tree)
        => previous.Ignored.Length != 0 && !tree.GetRoot().ContainsDiagnostics
            && previous.Declarations == Declarations(text, Bodies(tree), previous.Ignored);

    // Ordinals refer to outer declarations only. A local function or lambda
    // inside a host method must never shift the numbering of a shader method.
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
