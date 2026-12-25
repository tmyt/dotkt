using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

sealed partial class InlineExpansion
{
    internal (IBirStatement[] Body, IBirExpression Result) RouteReturns(
        IBirStatement[] body, bool unit, TypeNode returnType, string prefix)
    {
        if (!HasEarlyReturn(body))
        {
            var tailIndex = SourceScopeBinding.LastExecutable(body);
            if (!unit && tailIndex >= 0 && body[tailIndex] is BirReturn { Value.HasValue: true } tail)
                return (body[..tailIndex], HygieneClone(tail.Value.Value));
            if (!unit) return (body, TerminalNothing());
            if (tailIndex >= 0 && body[tailIndex] is BirReturn unitTail)
            {
                var statements = body[..tailIndex].ToList();
                if (unitTail.Value.OrDefault() is { } value && value is not BirConstant)
                    statements.Add(new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of(HygieneClone(value)) });
                body = statements.ToArray();
            }
            return (body, UnitConst());
        }
        var end = Pass.NextLabel();
        var resultType = returnType ?? new TypeNode.Fqn("kotlin.Unit");
        var resultSlot = unit ? null : Spliced(new BirVariable {
            Name = prefix + "ret", Type = CopyType(resultType),
            Init = OptionalField<IBirExpression>.Of(new BirDefaultValue { Type = CopyType(resultType) }),
        });
        var binding = resultSlot?.Binding.OrDefault();
        var routed = RouteStatementVector(body, binding, end).ToList();
        if (resultSlot != null) routed.Insert(0, resultSlot);
        routed.Add(new BirLabel { Id = end });
        return (routed.ToArray(), unit ? UnitConst() : new BirLocal { Binding = binding });
    }

    static IBirExpression TerminalNothing() => new BirThrowExpression {
        Value = OptionalField<IBirExpression>.Of(new BirConstant {
            Type = new TypeNode.Nullable(new TypeNode.Fqn("kotlin.Nothing")), Value = new BirLiteral.NullLiteral(),
        }),
    };

    static bool IsReturnBoundary(BirGraphValue node) => node is BirLocalFunction or BirNewClosure or BirNewDelegate or BirNewSam or BirNewSuspendLambda;

    static bool HasEarlyReturn(IBirStatement[] body)
    {
        bool Found(BirGraphValue node)
        {
            if (IsReturnBoundary(node) || node is IBirExecutablePayload) return false;
            if (node is BirReturn or BirReturnExpression) return true;
            var found = false;
            node.VisitChildren(child => found |= Found(child));
            return found;
        }
        var last = SourceScopeBinding.LastExecutable(body);
        for (var index = 0; index < body.Length; index++)
        {
            var node = (BirGraphValue)body[index];
            if (index == last && node is BirReturn tail)
            {
                if (tail.Value.HasValue && Found((BirGraphValue)tail.Value.Value)) return true;
            }
            else if (Found(node)) return true;
        }
        return false;
    }

    IBirStatement[] RouteStatementVector(IBirStatement[] statements, BirLocalBinding resultBinding, int end)
    {
        var result = new List<IBirStatement>();
        var resized = false;
        foreach (var statement in statements)
        {
            if (statement is BirReturn returned)
            {
                resized = true;
                var value = returned.Value.HasValue ? RouteReturnValue(returned.Value.Value, resultBinding, end) : null;
                AppendTransfer(result, value, resultBinding, end);
            }
            else
            {
                RouteReturnsInNode((BirGraphValue)statement, resultBinding, end);
                result.Add(statement);
            }
        }
        return resized ? result.ToArray() : statements;
    }

    static void AppendTransfer(List<IBirStatement> statements, IBirExpression value, BirLocalBinding resultBinding, int end)
    {
        if (value != null && resultBinding != null)
            statements.Add(new BirSetLocal { Binding = resultBinding, Value = OptionalField<IBirExpression>.Of(HygieneClone(value)) });
        else if (value != null && value is not BirConstant)
            statements.Add(new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of(HygieneClone(value)) });
        statements.Add(new BirGoto { Id = end });
    }

    IBirExpression RouteReturnValue(IBirExpression value, BirLocalBinding resultBinding, int end)
    {
        if (value is BirReturnExpression returned)
        {
            var nested = returned.Value.HasValue ? RouteReturnValue(returned.Value.Value, resultBinding, end) : null;
            var statements = new List<IBirStatement>();
            AppendTransfer(statements, nested, resultBinding, end);
            return new BirValueBlock {
                Stmts = statements.ToArray(),
                Result = OptionalField<IBirExpression>.Of(new BirThrowExpression {
                    Value = OptionalField<IBirExpression>.Of(UnitConst()),
                }),
            };
        }
        RouteReturnsInNode((BirGraphValue)value, resultBinding, end);
        return value;
    }

    void RouteReturnsInNode(BirGraphValue node, BirLocalBinding resultBinding, int end)
    {
        if (node == null || IsReturnBoundary(node) || node is IBirExecutablePayload) return;
        node.VisitSourceChildren(slot => {
            if (slot.Value is IBirExpression expression)
                slot.Replace((BirGraphValue)RouteReturnValue(expression, resultBinding, end));
            else RouteReturnsInNode(slot.Value, resultBinding, end);
        }, region => {
            var rewritten = RouteStatementVector(region.Statements, resultBinding, end);
            if (!ReferenceEquals(rewritten, region.Statements)) region.ReplaceStatements!(rewritten);
            if (region.Result is { } result)
                result.Replace((BirGraphValue)RouteReturnValue((IBirExpression)result.Value, resultBinding, end));
        });
    }
}
