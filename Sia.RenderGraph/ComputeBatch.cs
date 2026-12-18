namespace Sia.RenderGraph;

public sealed class ComputeBatch
{
    private enum State { Configuring, Ready, Failed }

    private readonly Dictionary<RenderGraphBufferHandle, ReadOnlyMemory<byte>> _uploads = [];
    private readonly Dictionary<RenderGraphBufferHandle, Memory<byte>> _readbacks = [];
    private readonly Dictionary<int, (uint X, uint Y, uint Z)> _groups = [];
    private volatile State _state;

    public ComputePlan Plan { get; }

    public static ComputeBatch Create(ComputePlan plan, Action<ComputeBatch>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var batch = new ComputeBatch(plan);
        try {
            configure?.Invoke(batch);
            batch._state = State.Ready;
            return batch;
        }
        catch {
            batch._state = State.Failed;
            throw;
        }
    }

    private ComputeBatch(ComputePlan plan)
    {
        Plan = plan;
        Uploads = _uploads.AsReadOnly();
        Readbacks = _readbacks.AsReadOnly();
    }

    public IReadOnlyDictionary<RenderGraphBufferHandle, ReadOnlyMemory<byte>> Uploads { get; }
    public IReadOnlyDictionary<RenderGraphBufferHandle, Memory<byte>> Readbacks { get; }

    public void ValidateSubmission(ComputePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (_state != State.Ready)
            throw new InvalidOperationException("The batch has not finished configuration.");
        if (Plan != plan)
            throw new ArgumentException("The batch must belong to the device's plan.", nameof(plan));
    }

    public void Upload(RenderGraphBufferHandle buffer, ReadOnlyMemory<byte> source)
    {
        ValidateTransfer(buffer, source.Length, upload: true);
        _uploads.Add(buffer, source);
    }

    public void Readback(RenderGraphBufferHandle buffer, Memory<byte> destination)
    {
        ValidateTransfer(buffer, destination.Length, upload: false);
        _readbacks.Add(buffer, destination);
    }

    public void SetWorkgroups(int declarationIndex, uint x, uint y = 1, uint z = 1)
    {
        ThrowIfSealed();
        var statuses = Plan.Graph.PassStatuses;
        if ((uint)declarationIndex >= (uint)statuses.Count ||
            !Plan.Graph.TryGetPass(statuses[declarationIndex].Handle, out var pass) ||
            Plan.Commands[pass!.ExecutionIndex].Kind != ComputeCommandKind.Dispatch)
            throw new ArgumentException("Expected a live direct dispatch.", nameof(declarationIndex));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(x, 65535u);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(y, 65535u);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(z, 65535u);
        _groups[declarationIndex] = (x, y, z);
    }

    public (uint X, uint Y, uint Z) GetWorkgroups(int declarationIndex)
        => _groups.GetValueOrDefault(declarationIndex, (1u, 1u, 1u));

    private void ValidateTransfer(RenderGraphBufferHandle buffer, int length, bool upload)
    {
        ThrowIfSealed();
        var resource = Plan.Graph.GetBuffer(buffer);
        if (!resource.Lifetime.IsUsed || !(resource.IsImported || (!upload && resource.IsExported)))
            throw new ArgumentException("The graph buffer is not available for this transfer.", nameof(buffer));
        if ((ulong)length != resource.Descriptor.Size)
            throw new ArgumentException($"Expected {resource.Descriptor.Size} bytes for '{resource.Descriptor.Name}'.");
    }

    private void ThrowIfSealed()
    {
        if (_state != State.Configuring) throw new InvalidOperationException("The batch is sealed.");
    }
}
