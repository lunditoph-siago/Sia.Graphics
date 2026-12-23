namespace Sia.Shader.Compiler.Tests.Fixtures;

internal static class IntegerShaders
{
    [ComputeShader(1)]
    public static void DivideByEight(StorageBuffer<uint> data)
    {
        var index = Gpu.GlobalInvocationId.X;
        data[index] = data[index] / 8u;
    }

    [ComputeShader(1)]
    public static void RemainderByThree(StorageBuffer<int> data)
    {
        var index = Gpu.GlobalInvocationId.X;
        data[index] = data[index] % 3;
    }

    [ComputeShader(1)]
    public static void Shift(StorageBuffer<uint> data, int count)
    {
        var index = Gpu.GlobalInvocationId.X;
        data[index] = data[index] << count;
    }
}
