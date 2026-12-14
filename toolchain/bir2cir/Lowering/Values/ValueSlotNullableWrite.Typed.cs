using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ValueSlotNullableWrite
{
    internal static void Apply(BirFileDeclaration root, ReferenceMetadataIndex refs, ValueTypeOracle isValue)
        => SourceGraphRewrite.Rewrite(root, (node, scope) => {
            if (node is BirPropertySet { Value.HasValue: true } write
                && ClrMemberResolution.SelectedPropertyStorage(write.MemberRef, write.SelectedStorage) is { } setter)
            {
                var source = BirGraphStaticType.Surface(write.Value.Value, scope);
                var target = ConcreteValueSlot(setter, write: true, refs, isValue);
                if (IsNullSource(write.Value.Value, source) && target is TypeNode.Fqn)
                    throw new InvalidOperationException(
                        $"bir2cir: cannot assign `null` to the value-type platform slot `{((TypeNode.Fqn)setter.DeclaringType.Value).Name}.{setter.Name.Value}` — a CLR "
                        + "value type has no null representation. Use an explicit Kotlin `Int?`-typed property for nullable value storage.");
                if (target != null && NullableTvErasureCallRealign.CoerceForOwnedFixedSlot(write.Value.Value, source, target, isValue, refs) is { } coerced)
                    write.Value = OptionalField<IBirExpression>.Of(coerced);
            }
            else if (node is BirPropertyGet read
                && ClrMemberResolution.SelectedPropertyStorage(read.MemberRef, read.SelectedStorage) is { } getter)
            {
                var target = ConcreteValueSlot(getter, write: false, refs, isValue);
                if (target == null) return node;
                read.Ret = target;
                if (read.Sty.HasValue) read.Sty = target;
            }
            return node;
        });

    static bool IsNullSource(IBirExpression value, TypeNode source)
        => source is TypeNode.Nullable { Of: TypeNode.Fqn { Name: "kotlin.Nothing" } }
            || value is BirConstant { Value.IsNull: true };
}
