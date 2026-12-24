namespace Sia.RenderGraph;

public sealed class ComputeQueue(int maxInFlight)
{
    private readonly Queue<int> _available = CreateSlots(maxInFlight);
    private readonly LinkedList<TaskCompletionSource<int>> _waiting = new();
    private bool _submitting;

    public async Task SubmitAsync(
        ComputePlan plan,
        Func<ComputePlan, int, Task> submit,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(submit);
        cancellationToken.ThrowIfCancellationRequested();

        var slot = await ReserveAsync(cancellationToken);
        try {
            Task completion;
            try {
                cancellationToken.ThrowIfCancellationRequested();
                completion = submit(plan, slot)
                    ?? throw new InvalidOperationException("Submission returned no completion task.");
            }
            finally {
                Advance();
            }
            await completion;
        }
        finally {
            Advance(completedSlot: slot);
        }
    }

    private static Queue<int> CreateSlots(int maxInFlight)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxInFlight);
        return new Queue<int>(Enumerable.Range(0, maxInFlight));
    }

    private ValueTask<int> ReserveAsync(CancellationToken token)
    {
        LinkedListNode<TaskCompletionSource<int>> waiter;
        lock (_waiting) {
            if (!_submitting && _available.TryDequeue(out var slot)) {
                _submitting = true;
                return new(slot);
            }
            waiter = _waiting.AddLast(
                new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously));
        }
        return token.CanBeCanceled ? WaitAsync(waiter, token) : new(waiter.Value.Task);
    }

    private async ValueTask<int> WaitAsync(
        LinkedListNode<TaskCompletionSource<int>> waiter,
        CancellationToken token)
    {
        var registration = token.Register(() => {
            lock (_waiting) {
                if (waiter.List is null) return;
                _waiting.Remove(waiter);
            }
            waiter.Value.SetCanceled(token);
        });
        try {
            return await waiter.Value.Task;
        }
        finally {
            registration.Unregister();
        }
    }

    private void Advance(int? completedSlot = null)
    {
        TaskCompletionSource<int> next;
        int slot;
        lock (_waiting) {
            if (completedSlot is int returned) _available.Enqueue(returned);
            else _submitting = false;

            if (_submitting || _waiting.First is not { } waiter || !_available.TryDequeue(out slot)) return;
            _waiting.RemoveFirst();
            _submitting = true;
            next = waiter.Value;
        }
        next.SetResult(slot);
    }
}
