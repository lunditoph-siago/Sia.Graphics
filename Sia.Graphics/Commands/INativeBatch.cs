namespace Sia.Graphics;

public readonly record struct NativeUse(Slice<BufferId, byte> View, Access Access);

public delegate void NativeAction<TContext, TState>(scoped ref TContext context, in TState state)
    where TContext : allows ref struct;

public interface INativeBatch<TContext> where TContext : allows ref struct
{
    public void RecordNative<TState>(
        scoped ReadOnlySpan<NativeUse> uses,
        in TState state,
        NativeAction<TContext, TState> record);
}
