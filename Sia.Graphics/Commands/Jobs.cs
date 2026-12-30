namespace Sia.Graphics;

public readonly record struct Sequence<TFirst, TNext>(TFirst First, TNext Next) : IComputeJob
    where TFirst : struct, IComputeJob
    where TNext : struct, IComputeJob
{
    public void Record<TCommands>(scoped ref TCommands commands)
        where TCommands : IComputeCommands, allows ref struct
    {
        First.Record(ref commands);
        Next.Record(ref commands);
    }
}

public static class Jobs
{
    public static Sequence<TFirst, TNext> Then<TFirst, TNext>(this TFirst first, TNext next)
        where TFirst : struct, IComputeJob
        where TNext : struct, IComputeJob => new(first, next);

    public static uint Groups(uint count, uint width)
    {
        ArgumentOutOfRangeException.ThrowIfZero(width);
        return count == 0 ? 0 : (count - 1) / width + 1;
    }
}
