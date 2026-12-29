using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using Sia.Shader.Compiler.Metadata;

namespace Sia.Shader.Compiler;

// The tool hands off both arrays for one sequential compilation. No caller may mutate them.
internal sealed class CompilationSession : IDisposable
{
    internal ReadOnlyMemory<byte> AssemblyImage { get; }
    internal ReadOnlyMemory<byte> IntrinsicImage { get; }
    internal PEReader Reader { get; }
    internal IntrinsicCatalog Intrinsics { get; }

    internal CompilationSession(byte[] assembly, byte[] intrinsics)
    {
        if (assembly.Length == 0) throw new ArgumentException("Shader assembly image is empty.", nameof(assembly));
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
