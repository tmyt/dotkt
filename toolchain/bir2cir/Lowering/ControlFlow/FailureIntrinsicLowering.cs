using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static class FailureIntrinsicLowering
{
    internal static BirGraphValue Rewrite(BirGraphValue node) =>
        node is BirCallStatic call && call.Owner.OrDefault() is TypeNode.Fqn { Name: "kotlin.internal.ir" }
        && call.Method.OrDefault() is "noWhenBranchMatchedException" or "throwUninitializedPropertyAccessException"
            ? new BirThrowExpression { Value = OptionalField<IBirExpression>.Of(new BirNew {
                Type = new TypeNode.Fqn("kotlin.IllegalStateException"),
                ArgTypes = new TypeNode[] { new TypeNode.Nullable(new TypeNode.Fqn("kotlin.String")) },
                Args = new IBirExpression[] { new BirConstant {
                    Type = new TypeNode.Fqn("kotlin.String"), Value = new BirLiteral.TextLiteral(call.Method.Value),
                } },
            }) } : null;
}
