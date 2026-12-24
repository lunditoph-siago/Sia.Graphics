namespace Sia.Graphics;

public interface ICopyBatch
{
    public void Copy(in Slice<BufferId, byte> source, in Slice<BufferId, byte> target);
}
