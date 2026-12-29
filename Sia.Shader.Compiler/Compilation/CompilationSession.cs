using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using Sia.Shader.Compiler.Metadata;

namespace Sia.Shader.Compiler;

internal sealed class CompilationSession : IDisposable
{
    internal ReadOnlyMemory<byte> AssemblyImage { get; }
    internal ReadOnlyMemory<byte> IntrinsicImage { get; }
    internal PEReader Reader { get; }
    internal IntrinsicCatalog Intrinsics { get; }

    internal CompilationSession(byte[] assembly, byte[] intrinsics)
    {
        if (assembly.Length == 0) throw new ArgumentException("Shader assembly image is empty.", nameof(assembly));
        // The session borrows both images for its lifetime.
        AssemblyImage = assembly;
        IntrinsicImage = intrinsics;
        Reader = new PEReader(ImmutableCollectionsMarshal.AsImmutableArray(assembly));
        try {
            Intrinsics = IntrinsicCatalog.OpenOwned(intrinsics);
        }
        catch {
            Reader.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        Intrinsics.Dispose();
        Reader.Dispose();
    }
}
