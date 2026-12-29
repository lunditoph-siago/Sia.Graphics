using System.Collections.Immutable;
using System.Reflection.PortableExecutable;
using Sia.Shader.Compiler.IL;
using Sia.Shader.Compiler.Legalization;
using Sia.Shader.Compiler.Metadata;
using Sia.Shader.Compiler.Model;
using Sia.Shader.Compiler.Translation.IR.ControlFlow;

namespace Sia.Shader.Compiler;

public sealed partial class CompilationSession : IDisposable
{
    private readonly PEReader _reader;
    private readonly IntrinsicCatalog _intrinsics;
    private CilCallResolver? _dependencyCalls;
    private bool _disposed;

    public ReadOnlyMemory<byte> AssemblyImage { get; }
    public ReadOnlyMemory<byte> IntrinsicImage { get; }

    public CompilationSession(ImmutableArray<byte> assembly, ImmutableArray<byte> intrinsics = default)
    {
        if (assembly.IsDefaultOrEmpty) throw new ArgumentException("Shader assembly image is empty.", nameof(assembly));
        AssemblyImage = assembly.AsMemory();
        IntrinsicImage = intrinsics.AsMemory();
        _reader = new PEReader(assembly);
        try {
            _intrinsics = IntrinsicCatalog.Open(intrinsics);
        }
        catch {
            _reader.Dispose();
            throw;
        }
    }

    public CilFrontendResult Analyze()
    {
        ThrowIfDisposed();
        return CilFrontend.Analyze(_reader, _intrinsics, "<memory>");
    }

    internal CanonicalModule Prepare(ShaderKernel kernel, KernelAbiLayout layout)
    {
        ThrowIfDisposed();
        return RuntimeShaderLowering.Prepare(_reader, _intrinsics, kernel, layout);
    }

    internal void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _dependencyCalls = null;
        _intrinsics.Dispose();
        _reader.Dispose();
    }
}
