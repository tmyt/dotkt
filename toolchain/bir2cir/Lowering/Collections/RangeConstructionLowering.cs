using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Value-position primitive ranges are realized after membership has consumed
// eligible endpoints; user range operators remain ordinary method calls.
static class RangeConstructionLowering
{
    public static BirFileDeclaration Apply(BirFileDeclaration root, System.Func<string, TypeNode.Fqn> rangeType)
        => (BirFileDeclaration)SourceGraphRewrite.Rewrite(root, (node, _) => Rewrite(node, rangeType));

    internal static string IntrinsicRange(BirCallInstance call, Func<string, string, bool> selectsStdlibMember = null)
    {
        // Kotlin primitive vocabulary can be bodyless in application BIR. In
        // the stdlib itself the same member has a source declaration ID.
        if (call.Method.OrDefault() is not ("rangeTo" or "rangeUntil")
            || call.ExternalMember.HasValue
            || call.OwnerType.OrDefault() is not TypeNode.Fqn { DeclarationAssembly: null, Args: null } owner
            || owner.ProducerRelative == true
            || call.DeclarationId.OrDefault() is { } id && selectsStdlibMember?.Invoke(id, owner.Name) != true) return null;
        return owner.Name switch {
            "kotlin.Byte" or "kotlin.Short" or "kotlin.Int" => "kotlin.ranges.IntRange",
            "kotlin.Long" => "kotlin.ranges.LongRange",
            "kotlin.Char" => "kotlin.ranges.CharRange",
            _ => null,
        };
    }

    static BirGraphValue Rewrite(BirGraphValue node, System.Func<string, TypeNode.Fqn> rangeType)
    {
        if (node is not BirCallInstance call || IntrinsicRange(call) is not { } range || !call.Recv.HasValue
            || call.Args.OrDefault() is not { Length: 1 } args) return node;
        var endpoint = new TypeNode.Fqn(range switch {
            "kotlin.ranges.LongRange" => "kotlin.Long",
            "kotlin.ranges.CharRange" => "kotlin.Char",
            _ => "kotlin.Int",
        });
        IBirExpression end = args[0];
        if (call.Method.Value == "rangeUntil")
            end = new BirBinaryOperation {
                Op = "-", Lhs = OptionalField<IBirExpression>.Of(end),
                Rhs = OptionalField<IBirExpression>.Of(new BirConstant {
                    Type = new TypeNode.Fqn(endpoint.Name == "kotlin.Long" ? "kotlin.Long" : "kotlin.Int"),
                    Value = new BirLiteral.IntegerLiteral(1),
                }),
            };
        return new BirNew { Type = rangeType(range),
            ArgTypes = new TypeNode[] { endpoint, endpoint }, Args = new[] { call.Recv.Value, end } };
    }
}
