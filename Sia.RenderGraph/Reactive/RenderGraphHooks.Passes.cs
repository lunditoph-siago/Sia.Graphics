using Sia.Reactive;
using Sia.RenderGraph;

namespace Sia.Graphics.Reactive;

public delegate void RenderGraphPassHandler<TState>(TState state, RenderGraphPassContext context);

public static partial class RenderGraphHooks
{
    public static RenderGraphRegistry UseRenderGraph(this ref Hooks hooks)
        => hooks.World.GetAddon<RenderGraphRegistry>();

    public static void UseRenderGraphRegistration<TDependencies>(this ref Hooks hooks,
        scoped in TDependencies dependencies,
        ReactiveEffectSetup<TDependencies, RenderGraphRegistration> register)
        where TDependencies : struct, IEquatable<TDependencies>
        => hooks.UseEffect(in dependencies, register,
            static (in RenderGraphRegistration registration) => registration.Dispose());

    public static void UseRenderGraphPass(
        this ref Hooks hooks,
        RenderGraphDeclarations registry,
        RenderGraphPassKey key,
        string name,
        RenderGraphPassDeclaration declaration,
        RenderGraphPassKind kind = RenderGraphPassKind.Render)
    {
        var order = UsePassOrder(ref hooks, registry);
        hooks.UseRenderGraphRegistration(
            new PassDependencies(registry, key, name, declaration, kind, order),
            static (in PassDependencies dependencies) =>
                dependencies.Registry.RegisterPass(
                    dependencies.Key,
                    dependencies.Name,
                    dependencies.Declaration,
                    dependencies.Kind,
                    dependencies.Order));
    }

    public static void UseRenderGraphPass<TDependencies>(
        this ref Hooks hooks,
        RenderGraphDeclarations registry,
        RenderGraphPassKey key,
        string name,
        in TDependencies dependencies,
        RenderGraphPassDeclaration<TDependencies> declaration,
        RenderGraphPassKind kind = RenderGraphPassKind.Render)
        where TDependencies : struct, IEquatable<TDependencies>
    {
        ArgumentNullException.ThrowIfNull(declaration);
        var order = UsePassOrder(ref hooks, registry);
        hooks.UseRenderGraphRegistration(
            new PassDependencies<TDependencies>(registry, key, name, dependencies, declaration, kind, order),
            static (in PassDependencies<TDependencies> value) => {
                var captured = value;
                return captured.Registry.RegisterPass(captured.Key, captured.Name,
                    pass => captured.Declaration(captured.Dependencies, pass), captured.Kind, captured.Order);
            });
    }

    private static long UsePassOrder(ref Hooks hooks, RenderGraphDeclarations registry)
    {
        var order = hooks.UseRef(static () => new PassOrder()).Value;
        if (!ReferenceEquals(order.Registry, registry)) {
            order.Registry = registry;
            order.Value = registry.ReservePassOrder();
        }
        return order.Value;
    }

    // Keep pipeline ownership across changes to the pass arguments and target size.
    private static long UsePipelineOrder(ref Hooks hooks, RenderGraphRegistry graph)
    {
        graph.CheckPassUpdate();
        var order = UsePassOrder(ref hooks, graph);
        hooks.UseEffect(new PipelinePass(graph, order),
            static (in PipelinePass pass) => pass,
            static (in PipelinePass pass) => pass.Graph.ReleasePipeline(pass.Order));
        return order;
    }

    private readonly record struct PipelinePass(RenderGraphRegistry Graph, long Order);

    // Keep frame values behind a stable reference. Only a change to the actual
    // resource declarations replaces the dependency tracked by UseEffect.
    private sealed class PassState<T> where T : struct
    {
        private RenderGraphPassDeclarationBuilder? _layout;
        private RenderGraphPassDeclarationBuilder _draft = new();
        public T Value;

        public RenderGraphPassDeclarationBuilder Begin()
        {
            _draft.Clear();
            return _draft;
        }

        public RenderGraphPassDeclarationBuilder Update(in T value)
        {
            if (_layout == null || !_layout.Matches(_draft)) {
                _layout = _draft;
                _draft = new();
            }
            Value = value;
            return _layout;
        }
    }

    public static void UseComputeRenderGraphPass(
        this ref Hooks hooks,
        RenderGraphDeclarations registry,
        RenderGraphPassKey key,
        string name,
        RenderGraphPassDeclaration declaration) =>
        hooks.UseRenderGraphPass(registry, key, name, declaration, RenderGraphPassKind.Compute);

    public static void UseComputeRenderGraphPass<TDependencies>(
        this ref Hooks hooks,
        RenderGraphDeclarations registry,
        RenderGraphPassKey key,
        string name,
        in TDependencies dependencies,
        RenderGraphPassDeclaration<TDependencies> declaration)
        where TDependencies : struct, IEquatable<TDependencies> =>
        hooks.UseRenderGraphPass(registry, key, name, in dependencies, declaration, RenderGraphPassKind.Compute);

    public static void UseRenderGraphPassHandler(
        this ref Hooks hooks,
        RenderGraphRegistry registry,
        RenderGraphPassKey key,
        RenderGraphPassHandler handler)
    {
        hooks.UseRenderGraphRegistration(
            new PassHandlerDependencies(registry, key, handler),
            static (in PassHandlerDependencies dependencies) =>
                dependencies.Registry.BindPassHandler(
                    dependencies.Key,
                    dependencies.Handler));
    }

    public static void UseRenderGraphPassHandler<TState>(
        this ref Hooks hooks,
        RenderGraphRegistry registry,
        RenderGraphPassKey key,
        in TState state,
        RenderGraphPassHandler<TState> handler)
        where TState : struct, IEquatable<TState>
    {
        ArgumentNullException.ThrowIfNull(handler);
        hooks.UseRenderGraphRegistration(
            new HandlerState<TState>(registry, key, state, handler),
            static (in HandlerState<TState> value) => {
                var captured = value;
                return value.Registry.BindPassHandler(value.Key, pass => captured.Handler(captured.State, pass));
            });
    }

    private readonly record struct HandlerState<TState>(
        RenderGraphRegistry Registry,
        RenderGraphPassKey Key,
        TState State,
        RenderGraphPassHandler<TState> Handler)
        where TState : struct, IEquatable<TState>;

    private readonly record struct PassDependencies(
        RenderGraphDeclarations Registry,
        RenderGraphPassKey Key,
        string Name,
        RenderGraphPassDeclaration Declaration,
        RenderGraphPassKind Kind,
        long Order);

    private readonly record struct PassDependencies<TDependencies>(
        RenderGraphDeclarations Registry,
        RenderGraphPassKey Key,
        string Name,
        TDependencies Dependencies,
        RenderGraphPassDeclaration<TDependencies> Declaration,
        RenderGraphPassKind Kind,
        long Order)
        where TDependencies : struct, IEquatable<TDependencies>;

    private sealed class PassOrder
    {
        public RenderGraphDeclarations? Registry { get; set; }

        public long Value { get; set; }
    }

    private readonly record struct PassHandlerDependencies(
        RenderGraphRegistry Registry,
        RenderGraphPassKey Key,
        RenderGraphPassHandler Handler);
}
