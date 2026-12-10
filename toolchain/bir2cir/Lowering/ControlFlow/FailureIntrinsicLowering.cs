using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static class FailureIntrinsicLowering
{
    internal static BirGraphValue Rewrite(BirGraphValue node, ReferenceMetadataIndex references)
    {
        if (node is not BirCallStatic call || call.Owner.OrDefault() is not TypeNode.Fqn { Name: "kotlin.internal.ir" }
            || call.Method.OrDefault() is not ("noWhenBranchMatchedException" or "throwUninitializedPropertyAccessException"))
            return null;

        var text = new TypeNode.Fqn("kotlin.String");
        TypeNode[] parameters = [new TypeNode.Nullable(text)];
        var constructor = references.CompilerRuntimeConstructor("kotlin.IllegalStateException", parameters);
        return new BirThrowExpression { Value = OptionalField<IBirExpression>.Of(new BirNew {
            Type = constructor.Owner, ArgTypes = parameters,
            ConstructorDeclarationId = constructor.Identity == null ? default(OptionalField<string>) : constructor.Identity,
            Args = new IBirExpression[] { new BirConstant { Type = text, Value = new BirLiteral.TextLiteral(call.Method.Value) } },
        }) };
    }
}
