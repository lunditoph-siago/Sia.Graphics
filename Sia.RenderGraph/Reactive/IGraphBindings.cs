namespace Sia.Graphics.Reactive;

/// <summary>Declare graph accesses up front and resolve each live resource inside its pass.</summary>
public interface IGraphBindings<TArgs>
    where TArgs : struct, IBindings<BufferId, TextureId>
{
    public void Declare(RenderGraphPassDeclarationBuilder pass);

    public TArgs Resolve(RenderGraphPassContext context);
}
