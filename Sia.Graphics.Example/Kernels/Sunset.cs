using Sia.Math;
using Sia.Shader;

namespace Sia.Graphics.Example;

public static class Sunset
{
    [VertexShader]
    public static void Vertex()
    {
        var index = Gpu.VertexIndex;
        Gpu.SetPosition(index == 1u ? 3f : -1f, index == 2u ? 3f : -1f, 0f, 1f);
    }

    [FragmentShader]
    public static void Fragment(float width, float height)
    {
        var x = (Gpu.GetFragmentPosition(0) - width * 0.5f) / height;
        var y = Gpu.GetFragmentPosition(1) / height - 0.62f;
        var depth = math.abs(y);
        var ripple = math.sin(340f * y + 6f * math.sin(28f * x + 80f * y));
        var u = y > 0f ? x + ripple * depth * 0.34f : x;
        var v = y > 0f ? depth + ripple * 0.012f : depth;

        var distance = math.sqrt(u * u + (v - 0.16f) * (v - 0.16f));
        var halo = 1f / (1f + 12f * distance * distance);
        var sun = math.saturate((0.155f - distance) * height);
        var ridge = 0.055f + x * x * 0.33f + 0.042f * math.sin(13f * u)
            + 0.021f * math.sin(29f * u) + 0.009f * math.sin(73f * u);
        var sky = math.saturate((v - ridge) * height);
        var reflection = y > 0f ? 0.54f + 0.15f * ripple : 1f;
        var light = sky * reflection;
        var glow = math.saturate(1f - v * 1.8f);
        Gpu.SetOutput(0,
            0.06f + light * (0.65f * glow + 0.62f * halo + sun),
            0.07f + light * (0.16f * glow + 0.28f * halo + 0.52f * sun),
            0.19f + light * (0.32f + 0.18f * v + 0.25f * sun), 1f);
    }

    // Count is the total number of pixels. For large images use Pack2D to stay within the X group limit.
    [ComputeShader(64)]
    public static void Pack(Texture2D color, StorageBuffer<uint> pixels, uint width, uint count)
    {
        var i = Gpu.GlobalInvocationId.X;
        if (i >= count) return;
        pixels[i] = LoadPixel(color, (int)(i % width), (int)(i / width));
    }

    [ComputeShader(8, 8, 1)]
    public static void Pack2D(Texture2D color, StorageBuffer<uint> pixels, uint width, uint height)
    {
        var x = Gpu.GlobalInvocationId.X;
        var y = Gpu.GlobalInvocationId.Y;
        if (x >= width || y >= height) return;
        pixels[y * width + x] = LoadPixel(color, (int)x, (int)y);
    }

    private static uint LoadPixel(Texture2D color, int x, int y)
    {
        var r = (uint)(color.Load(x, y, 0u) * 255f + 0.5f);
        var g = (uint)(color.Load(x, y, 1u) * 255f + 0.5f);
        var b = (uint)(color.Load(x, y, 2u) * 255f + 0.5f);
        return r | (g << 8) | (b << 16) | 0xff000000u;
    }
}
