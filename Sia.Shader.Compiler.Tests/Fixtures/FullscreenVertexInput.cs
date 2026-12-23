namespace Sia.Shader.Compiler.Tests.Fixtures;

internal readonly struct FullscreenVertexInput(uint vertexIndex, uint instanceIndex)
{
    [VertexIndex]
    public readonly uint VertexIndex = vertexIndex;

    [InstanceIndex]
    public readonly uint InstanceIndex = instanceIndex;
}
