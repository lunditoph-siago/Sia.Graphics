#if !BROWSER
using Sia.GLFW;

namespace Sia.Graphics.Example;

internal static class Preview
{
    public static void Show(string backend, uint[] pixels)
    {
        Glfw.Initialize();
        GlfwWindow window = default;
        try {
            window = Glfw.CreateWindow(new(Scene.Width, Scene.Height, $"Sia.Graphics · Sunset · {backend}"),
                new GlfwWindowOptions(ClientApi.OpenGL));
            Glfw.MakeContextCurrent(window);
            Display(window, pixels);
        }
        finally {
            Glfw.DestroyWindow(ref window);
            Glfw.Terminate();
        }
    }

    // GLFW's compatibility context only displays the finished RGBA readback.
    private static unsafe void Display(GlfwWindow window, uint[] pixels)
    {
        var viewport = (delegate* unmanaged<int, int, int, int, void>)Glfw.GetProcAddress("glViewport");
        var position = (delegate* unmanaged<float, float, void>)Glfw.GetProcAddress("glRasterPos2f");
        var zoom = (delegate* unmanaged<float, float, void>)Glfw.GetProcAddress("glPixelZoom");
        var draw = (delegate* unmanaged<int, int, uint, uint, uint*, void>)Glfw.GetProcAddress("glDrawPixels");
        if (viewport == null || position == null || zoom == null || draw == null)
            throw new NotSupportedException("Preview requires OpenGL 1.1. Use --output sunset.ppm for offscreen rendering.");

        const uint rgba = 0x1908, unsignedByte = 0x1401;
        while (!Glfw.ShouldClose(window)) {
            var size = Glfw.GetFramebufferSize(window);
            if (size.Width > 0 && size.Height > 0) {
                viewport(0, 0, size.Width, size.Height);
                position(-1, 1);
                zoom((float)size.Width / Scene.Width, -(float)size.Height / Scene.Height);
                fixed (uint* data = pixels)
                    draw(Scene.Width, Scene.Height, rgba, unsignedByte, data);
                Glfw.SwapBuffers(window);
            }
            Glfw.WaitEvents();
        }
    }
}
#endif
