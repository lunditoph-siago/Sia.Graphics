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
        return swapChain.RenderFrame(size, (swapChain, pipeline, createArgs, draw), static (state, scoped in frame) => {
            var desc = frame.Desc;
            var args = state.createArgs(new(desc.Width, desc.Height));
            using var batch = state.swapChain.Device.Queue.Begin();
            if (!batch.TryRender(out var render)) throw new NotSupportedException("Render commands unavailable.");
            render.Draw(frame.Clear(), state.pipeline, args, state.draw);
            return batch.Submit();
        });
    }
}
