using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

internal sealed record UnsignedArrayCallableBoundary(UnsignedArrayView Result, UnsignedArrayView[] Parameters);

static class UnsignedArrayViewLowering
{
    // Source producers state when a checked semantic result should be read in
    // its native form. The final physical pass owns the actual getter call.
    internal static BirCast NativeValue(UnsignedArrayView view, IBirExpression nominal) => new() {
        Type = view.Native, E = OptionalField<IBirExpression>.Of(nominal),
        DirectUnsignedArrayView = view, UnsignedArrayExtraction = view,
    };

    internal static void RecordDirectValues(BirFileDeclaration root, ReferenceMetadataIndex refs)
    {
        if (refs == null) return;
        SourceGraphRewrite.Rewrite(root, (node, locals) => {
            if (node is IBirExpression value && node.DirectUnsignedArrayView == null &&
                BirGraphStaticType.Surface(value, locals) is TypeNode source &&
                refs.UnsignedView(source) is { } selected && !IsPhysicalCarrier(source))
                node.DirectUnsignedArrayView = selected;
            return node;
        });
    }

    static bool IsPhysicalCarrier(TypeNode type) => type switch {
        TypeNode.Mod modifier => IsPhysicalCarrier(modifier.Of),
        TypeNode.Nullable nullable => IsPhysicalCarrier(nullable.Of),
        TypeNode.Oblivious oblivious => IsPhysicalCarrier(oblivious.Of),
        TypeNode.Fqn { Assembly: not null } or TypeNode.Fqn { LocalDefinition: true } => true,
        _ => false,
    };
}
