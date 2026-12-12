using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Resolve the lateinit null-check's failure path to an ordinary construction.
// The same exact constructor binder handles it; ilemit only evaluates and throws.
static partial class LateinitGetLowering
{
    internal static void ApplyAll(IReadOnlyList<BirFileDeclaration> roots, ReferenceMetadataIndex references)
    {
        const string exceptionType = "kotlin.UninitializedPropertyAccessException";
        var text = new TypeNode.Fqn("kotlin.String");
        TypeNode[] parameters = [new TypeNode.Nullable(text)];
        foreach (var root in roots) Walk(root);

        void Walk(BirGraphValue node)
        {
            if (node is IBirExecutablePayload) return;
            node.VisitChildSlots(slot => Walk(slot.Value));
            if (node is not BirLateinitGet read || read.Exception.HasValue) return;
            var name = read.LateinitSourceName.OrDefault() ?? read.Name.OrDefault()
                ?? throw new InvalidOperationException("lateinitGet has no property name");
            read.Exception = OptionalField<IBirExpression>.Of(ClrMemberResolution.RuntimeConstruction(references, exceptionType,
                parameters, new IBirExpression[] { new BirConstant {
                    Type = text,
                    Value = new BirLiteral.TextLiteral($"lateinit property {name} has not been initialized"),
                } }));
            read.LateinitSourceName = default;
        }
    }
}
