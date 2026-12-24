namespace Sia.Graphics;

public abstract partial class GraphicsDevice<TBuffer, TCommands, TTexture>
{
    // One ordered queue. Releases run on the device's serialized caller, never on a driver callback.
    private readonly Queue<(ulong Submission, Action Release)> _retired = [];

    private bool IsPending(ulong submission)
        => (_needsCompletion && submission == _submitted)
            || (_pending.TryGetValue(submission, out var completion) && !completion.IsCompleted);

    private void Retire(Action release)
    {
        if (IsPending(_submitted))
            _retired.Enqueue((_submitted, release));
        else release();
    }

    private void Collect()
    {
        while (_retired.TryPeek(out var item)) {
            if (IsPending(item.Submission)) break;
            _retired.Dequeue().Release();
        }
    }
}
