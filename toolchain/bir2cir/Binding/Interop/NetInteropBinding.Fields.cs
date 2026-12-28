using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;

static partial class NetInteropBinding
{
    internal static BirMemberReference ProjectedFieldReference(BirGraphValue node, ReferenceMetadataIndex refs,
        Func<TypeNode.Fqn, TypeNode.Fqn> projectOwner)
    {
        (string key, TypeNode owner, bool isStatic) = node switch {
            BirFieldGet field => (field.NativeFieldKey.OrDefault(), field.OwnerType.OrDefault(), false),
            BirFieldSetExpression field => (field.NativeFieldKey.OrDefault(), field.OwnerType.OrDefault(), false),
            BirSetField field => (field.NativeFieldKey.OrDefault(), field.OwnerType.OrDefault(), false),
            BirStaticFieldGet field => (field.NativeFieldKey.OrDefault(), field.OwnerType.OrDefault(), true),
            BirStaticFieldSet field => (field.NativeFieldKey.OrDefault(), field.OwnerType.OrDefault(), true),
            _ => default,
        };
        if (key == null) return null;
        var selected = SelectedProjectedField(refs, owner, key, isStatic, out var receiver, out var definition);
        if (isStatic) receiver = (TypeNode.Fqn)CloseStaticOwner(receiver, definition);
        if (receiver.Args is { Length: > 0 })
            receiver = projectOwner(receiver);
        return BirMemberReference.FromPhysical(
            ClrMemberReferences.FieldRefOf(refs, null, selected, definition, receiver.Args));
    }

    internal static void BindProjectedField(BirGraphValue node, ReferenceMetadataIndex refs,
        Func<TypeNode.Fqn, TypeNode.Fqn> projectOwner)
    {
        var reference = ProjectedFieldReference(node, refs, projectOwner);
        if (reference == null) return;
        ClrMemberResolution.StampSelectedField(node, ClrMemberResolution.ExactDeclaringOwner(reference), reference);
        switch (node)
        {
            case BirFieldGet field: field.NativeFieldKey = default; field.CompanionCall = default; break;
            case BirFieldSetExpression field: field.NativeFieldKey = default; field.CompanionCall = default; break;
            case BirSetField field: field.NativeFieldKey = default; break;
            case BirStaticFieldGet field: field.NativeFieldKey = default; field.CompanionCall = default; break;
            case BirStaticFieldSet field: field.NativeFieldKey = default; field.CompanionCall = default; break;
        }
    }

    internal static FieldInfo SelectedProjectedField(ReferenceMetadataIndex refs, TypeNode owner, string key, bool isStatic,
        out TypeNode.Fqn receiver, out Type definition)
    {
        if (UnwrapFqn(owner) is not { DeclarationAssembly: not null } scoped
            || ClrMemberResolution.ResolveOwnerType(scoped, refs) is not { } open)
            throw new InvalidOperationException("The selected CLR field has no resolved declaring owner");
        receiver = scoped;
        definition = open;
        var flags = BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic
            | (isStatic ? BindingFlags.Static : BindingFlags.Instance);
        // The projected key already selects the FieldDef. CLR visibility controls
        // how the authorized use is lowered, not which declaration was selected.
        FieldInfo SelectedOn(Type type) => ClrDeclarationMatching.SafeDef(type).GetFields(flags).SingleOrDefault(field =>
            refs.MatchesNativeField(field, key));

        // A projected Kotlin static may be stored on the generic owner's
        // declared non-generic carrier. The scoped placement admits that
        // TypeDef; only the original raw key selects the field on it.
        if (isStatic && scoped.Args is not { Length: > 0 }
            && refs.TryGenericStaticCarrier(scoped, out var carrier)
            && ClrMemberResolution.ResolveOwnerType(carrier, refs) is { } carrierType
            && SelectedOn(carrierType) is { } moved)
        {
            receiver = carrier;
            definition = carrierType;
            return moved;
        }
        // An inherited use may carry the derived receiver. Its raw key, not
        // the receiver's display name or a hiding FieldDef, selects the row.
        for (var view = open; view != null; view = view.BaseType)
            if (SelectedOn(view) is { } selected)
                return selected;
        throw new InvalidOperationException($"The selected CLR field is absent from '{scoped.Name}'");
    }
}
