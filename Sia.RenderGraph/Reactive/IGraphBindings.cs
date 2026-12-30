namespace Sia.Graphics.Reactive;

public interface IGraphBindings<TArgs>
    where TArgs : struct, IBindings<BufferId, TextureId>
{
    public void Declare(RenderGraphPassDeclarationBuilder pass);

    public TArgs Resolve(RenderGraphPassContext context);
}
