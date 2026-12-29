namespace Sia.Graphics;

public abstract partial class GraphicsDevice<TBuffer, TCommands, TTexture>
{
    private readonly Queue<(ulong Submission, Action Release)> _retired = [];

    private bool NeedsRetention(ulong submission)
        => (_needsCompletion && submission == _submitted)
            || (_pending.TryGetValue(submission, out var completion) && !completion.IsCompletedSuccessfully);

    private void Retire(Action release)
    {
        if (NeedsRetention(_submitted))
            _retired.Enqueue((_submitted, release));
        else release();
    }

    private void Collect()
    {
        while (_retired.TryPeek(out var item)) {
            // A failed ticket does not prove the GPU has finished using the resource.
            if (NeedsRetention(item.Submission)) break;
            _retired.Dequeue().Release();
        }
    }
}
