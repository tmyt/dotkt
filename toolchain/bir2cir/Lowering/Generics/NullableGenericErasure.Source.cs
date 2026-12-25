using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class NullableGenericErasure
{
    // A nullable value bound admits both V and V?. Their generic arguments are
    // physically V and object, neither of which satisfies Nullable<V>. Drop only
    // that constraint row and keep the full Kotlin bounds in their source frame.
    internal static BirFileDeclaration EraseValueBounds(BirFileDeclaration root, ValueTypeOracle isValue) =>
        (BirFileDeclaration)SourceConstraintErasure.Apply(root, constraints => {
            var retained = PhysicalValueBounds(constraints, isValue);
            return (retained, !ReferenceEquals(retained, constraints));
        }, includeEmptyBounds: false,
        ownsConstraints: node => node is not (BirMethodImpl or BirInheritedImplementation { NativeMethodKey.HasValue: true }));

    internal static TypeNode[] PhysicalValueBounds(TypeNode[] constraints, ValueTypeOracle isValue)
    {
        bool IsUnrepresentable(TypeNode bound) => bound is TypeNode.Nullable { Of: TypeNode.Fqn value } && isValue(value);
        return constraints.Any(IsUnrepresentable)
            ? constraints.Where(bound => !IsUnrepresentable(bound)).ToArray() : constraints;
    }

    // Capture source carriers before declaration slots are erased.
    internal static void Apply(BirFileDeclaration root, ValueTypeOracle isValue,
        SupertypeGraph.NullableEdgeProjections edgeProjections = null)
    {
        PreserveSourceFacts(root, isValue);
        EraseSourceTypes(root, isValue, edgeProjections);
    }

    static void EraseSourceTypes(BirGraphValue node, ValueTypeOracle isValue,
        SupertypeGraph.NullableEdgeProjections edgeProjections, Pos position = Pos.Slot)
    {
        if (node is IBirExecutablePayload) return;
        var kind = (node as BirGraphNode)?.Tag;
        var changedResult = false;
        node.RewriteOwnTypeFieldsInPlace((field, ownership, type) => {
            if (NullableRepresentationViews.Frozen(ownership)
                || ownership == BirGenericFrameRole.OverrideDeclaration) return type;
            var erased = Erase(type, PositionForField(field, kind, position), isValue);
            if (edgeProjections != null && field is "interfaces" or "base"
                && node is IBirTypeDeclaration declaration && declaration.Name.HasValue
                && type is TypeNode.Fqn source && erased is TypeNode.Fqn physical && source != physical)
                edgeProjections.Record(declaration.Name.Value, source, physical);
            if (field is "ret" or "dynRet" && !erased.Equals(type)) changedResult = true;
            return erased;
        });
        node.VisitOwnChildSlots((field, ownership, slot) => {
            if (!NullableRepresentationViews.Frozen(ownership)
                && ownership != BirGenericFrameRole.OverrideDeclaration)
                EraseSourceTypes(slot.Value, isValue, edgeProjections, PositionForField(field, kind, position));
        });
        if (!changedResult) return;
        // Ret/dynRet are declaration shapes, not necessarily this occurrence's
        // instantiated result. Consume only a stamp refuted by the shared
        // sanity relation, just as NodeType.DropStampIfStale does on late DOM.
        TypeNode stamp = null;
        node.VisitOwnTypeFields((field, type) => { if (field == "sty") stamp = type; });
        if (stamp == null) return;
        var stale = false;
        node.VisitOwnTypeFields((field, type) => {
            if (field is "ret" or "dynRet" && !IrSanity.StampAgrees(stamp, type)) stale = true;
        });
        if (stale) node.ClearResultTypeStamp();
    }
}
