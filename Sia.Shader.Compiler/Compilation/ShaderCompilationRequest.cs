namespace Sia.Shader.Compiler;

public sealed record ShaderCompilationRequest(ReadOnlyMemory<byte> AssemblyImage, int MetadataToken,
    ReadOnlyMemory<byte> IntrinsicImage = default)
{
    public ShaderTarget Target { get; init; } = ShaderTarget.Default;
}
