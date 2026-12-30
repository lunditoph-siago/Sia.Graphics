using Sia.Shader.Compiler.Translation.IR;

namespace Sia.Shader.Compiler;

internal static class WavefrontCountdown
{
    private const uint k_Width = 4;
    public const uint ShortBudget = 32;

    public static Block Expand(Block source, bool entry = false)
    {
        if (source.Statements.OfType<Statement.Loop>().ToArray() is not [var loop] ||
            loop.BreakIf is not null || loop.Body.Statements is not [.., Statement.If guard] ||
            guard.Reject.Statements is not [.., Statement.Break] ||
            guard.Condition is not Expression.Binary { Operator: "&" } test ||
            Counter(test.Left) is not { } budget || Counter(test.Right) is not { } count ||
            budget == count) return source;

        var step = new Block();
        step.Statements.AddRange(loop.Body.Statements.Take(loop.Body.Statements.Count - 1));
        step.Statements.AddRange(guard.Accept.Statements);
        var stores = new List<Statement.Store>();
        var size = 0;
        bool Collect(Block block)
        {
            foreach (var statement in block.Statements) {
                if (++size > 64) return false;
                switch (statement) {
                    case Statement.Store { Target: Expression.Reference } store:
                        stores.Add(store);
                        break;
                    case Statement.If branch when Collect(branch.Accept) && Collect(branch.Reject):
                    case Statement.Declare { Mutable: false }:
                    case Statement.Break:
                        break;
                    default: return false;
                }
            }
            return true;
        }

        bool Decrements(Expression.Load counter)
        {
            if (stores.Any(s => s.Target == counter.Pointer) ||
                loop.Continuing.Statements.OfType<Statement.Store>().Where(s => s.Target == counter.Pointer)
                    .ToArray() is not [{ Value: Expression.Load { Pointer: Expression.Reference next } }] ||
                loop.Continuing.Statements.OfType<Statement.Store>().Any(s => s.Target == next) ||
                stores.Where(s => s.Target == next).ToArray() is not [var update] ||
                update.Value is not Expression.Binary { Operator: "-", Left: var input, Right: Expression.Literal { Value: 1u } } ||
                input != counter) return false;
            return step.Statements.Contains(update) ||
                step.Statements is [.., Statement.If { Accept.Statements: [.., Statement.Break] } exit] &&
                exit.Reject.Statements.Contains(update);
        }

        if (loop.Continuing.Statements.Any(static s => s is not Statement.Store { Target: Expression.Reference }) ||
            !Collect(step) || !Decrements(budget) || !Decrements(count)) return source;
        step.Statements.AddRange(loop.Continuing.Statements);

        var limit = new Expression.Reference("sia_limit", ShaderType.U32);
        var done = new Expression.Reference("sia_finished", new ShaderType.Pointer(ShaderType.Bool, AddressSpace.Function));
        var n = new Expression.Call("min", [count, budget], ShaderType.U32, CallBinding.Builtin);
        var remaining = new Expression.Binary("-", count, limit, ShaderType.U32);
        var partial = new Block { Statements = { new Statement.Store(done, Expression.Bool(false)), new Statement.Break() } };
        var fast = new Block();
        fast.Statements.Add(new Statement.If(new Expression.Binary("<", remaining, Expression.U32(k_Width), ShaderType.Bool), partial, new()));
        for (var i = 0; i < k_Width; i++) fast.Statements.Add(new Statement.Nested(step));
        var tail = new Block();
        tail.Statements.AddRange(loop.Body.Statements.Take(loop.Body.Statements.Count - 1));
        tail.Statements.Add(guard with { Condition = new Expression.Binary(">", count, limit, ShaderType.Bool) });

        var result = new Block();
        foreach (var statement in source.Statements) {
            if (statement != loop) {
                result.Statements.Add(statement);
                continue;
            }
            var expanded = result;
            if (entry) {
                var bounded = new Expression.Binary("<=", count, budget, ShaderType.Bool);
                var small = new Expression.Binary("<=", budget, Expression.U32(ShortBudget), ShaderType.Bool);
                var body = new Block();
                body.Statements.AddRange(loop.Body.Statements.SkipLast(1));
                body.Statements.Add(guard with { Condition = test.Right });
                var direct = new Block { Statements = { loop with { Body = body } } };
                expanded = new();
                result.Statements.Add(new Statement.If(new Expression.Binary("&", small, bounded, ShaderType.Bool), direct, expanded));
            }
            expanded.Statements.Add(new Statement.Declare(limit.Name, ShaderType.U32, new Expression.Binary("-", count, n, ShaderType.U32), false));
            expanded.Statements.Add(new Statement.Declare(done.Name, ShaderType.Bool, Expression.Bool(true)));
            expanded.Statements.Add(new Statement.Loop(fast, new()));
            var rest = new Block { Statements = { loop with { Body = tail } } };
            expanded.Statements.Add(new Statement.If(new Expression.Unary("!", new Expression.Load(done), ShaderType.Bool), rest, new()));
        }
        return result;
    }

    private static Expression.Load? Counter(Expression condition) => condition is Expression.Binary {
        Operator: "!=",
        Left: Expression.Load { Pointer: Expression.Reference, Type: ShaderType.Scalar { Kind: ScalarKind.Uint, Width: 4 } } load,
        Right: Expression.Construct { Components.Count: 0 } or Expression.Literal { Value: 0u }
    } ? load : null;
}
