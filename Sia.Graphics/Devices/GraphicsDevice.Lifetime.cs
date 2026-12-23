namespace Sia.Graphics;

public abstract partial class GraphicsDevice<TBuffer, TCommands, TTexture>
{
    // One ordered queue. Releases run on the device's serialized caller, never on a driver callback.
    private readonly Queue<(ulong Submission, Action Release)> _retired = [];

    private void Retire(Action release)
    {
        if (_pending.TryGetValue(_submitted, out var completion) && !completion.IsCompleted)
            _retired.Enqueue((_submitted, release));
        else release();
    }

    private void Collect()
    {
        while (_retired.TryPeek(out var item)) {
            if (_pending.TryGetValue(item.Submission, out var completion) && !completion.IsCompleted) break;
            _retired.Dequeue().Release();
        }
    }
}
