namespace Sia.Graphics;

/// <summary>Submit the work that writes the borrowed frame and return its ticket.</summary>
public delegate Ticket SubmitFrame<TState>(TState state, scoped in SurfaceFrame frame)
    where TState : allows ref struct;

public static class SwapChainExtensions
{
    public static FrameStatus RenderFrame<TState>(this ISwapChain chain, PixelSize size, TState state,
        SubmitFrame<TState> submit)
        where TState : allows ref struct
    {
        ArgumentNullException.ThrowIfNull(submit);
        var status = chain.Acquire(size, out var frame);
        if (status != FrameStatus.Success) return status;
        using (frame) {
            return frame.Present(submit(state, in frame));
        }
    }

    public static FrameStatus Draw<TArgs>(this ISwapChain swapChain, PixelSize size,
        RenderPipeline<TArgs> pipeline, Func<PixelSize, TArgs> createArgs, DrawRange draw)
        where TArgs : struct, IBindings<BufferId, TextureId>
    {
        ArgumentNullException.ThrowIfNull(createArgs);
        return swapChain.Draw(size, pipeline, createArgs, static (factory, actual) => factory(actual), draw);
    }

    public static FrameStatus Draw<TState, TArgs>(this ISwapChain swapChain, PixelSize size,
        RenderPipeline<TArgs> pipeline, TState state, Func<TState, PixelSize, TArgs> createArgs, DrawRange draw)
        where TArgs : struct, IBindings<BufferId, TextureId>
    {
        ArgumentNullException.ThrowIfNull(createArgs);
        return swapChain.RenderFrame(size, (swapChain, pipeline, state, createArgs, draw), static (call, scoped in frame) => {
            var desc = frame.Desc;
            var args = call.createArgs(call.state, new(desc.Width, desc.Height));
            using var batch = call.swapChain.Device.Queue.Begin();
            if (!batch.TryRender(out var render)) throw new NotSupportedException("Render commands unavailable.");
            render.Draw(frame.Clear(), call.pipeline, args, call.draw);
            return batch.Submit();
        });
    }
}
