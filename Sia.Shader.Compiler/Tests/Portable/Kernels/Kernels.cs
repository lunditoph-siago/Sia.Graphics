using Sia.Shader;

public static class Kernels
{
    [ComputeShader(64)]
    public static void Transform(ReadOnlyStorageBuffer<float> source, StorageBuffer<float> destination, uint count)
    {
        var index = Gpu.GlobalInvocationId.X;
        if (index < count)
            destination[index] = source[index] * 2.0f + 1.0f;
    }

    [ComputeShader(64)]
    public static void Sample(Texture2D color, Sampler sampler, StorageBuffer<float> destination, uint count)
    {
        var index = Gpu.GlobalInvocationId.X;
        if (index < count)
            destination[index] += color.SampleLevel(sampler, 0.5f, 0.5f, 0.0f, 0u);
    }

    [VertexShader]
    public static void Vertex()
    {
        var index = Gpu.VertexIndex;
        var x = index == 1u ? 3f : -1f;
        var y = index == 2u ? 3f : -1f;
        Gpu.SetPosition(x, y, 0f, 1f);
    }

    [FragmentShader]
    public static void Fragment() => Gpu.SetOutput(0, 1f, 0f, 0f, 1f);
}
