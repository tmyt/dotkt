using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static class FailureIntrinsicLowering
{
    internal static BirGraphValue Rewrite(BirGraphValue node, ReferenceMetadataIndex references)
    {
        if (node is not BirIrOperation { Op.Value: "noWhenBranchMatchedException" } call) return null;

        var text = new TypeNode.Fqn("kotlin.String");
        TypeNode[] parameters = [new TypeNode.Nullable(text)];
        return new BirThrowExpression { Value = OptionalField<IBirExpression>.Of(ClrMemberResolution.RuntimeConstruction(references,
            "kotlin.IllegalStateException", parameters,
            new IBirExpression[] { new BirConstant { Type = text, Value = new BirLiteral.TextLiteral(call.Op.Value) } })) };
    }
}
