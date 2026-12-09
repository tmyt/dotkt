using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;

static partial class NetInteropBinding
{
    static bool BindProjectedField(BirGraphValue node, ReferenceMetadataIndex refs)
    {
        (string key, TypeNode owner, bool isStatic) = node switch {
            BirFieldGet field => (field.NativeFieldKey.OrDefault(), field.OwnerType.OrDefault(), false),
            BirFieldSetExpression field => (field.NativeFieldKey.OrDefault(), field.OwnerType.OrDefault(), false),
            BirSetField field => (field.NativeFieldKey.OrDefault(), field.OwnerType.OrDefault(), false),
            BirStaticFieldGet field => (field.NativeFieldKey.OrDefault(), field.OwnerType.OrDefault(), true),
            BirStaticFieldSet field => (field.NativeFieldKey.OrDefault(), field.OwnerType.OrDefault(), true),
            _ => default,
        };
        if (key == null) return false;
        if (UnwrapFqn(owner) is not { DeclarationAssembly: not null } receiver
            || ClrMemberResolution.ResolveOwnerType(receiver, refs) is not { } definition)
            throw new InvalidOperationException("The selected CLR field has no resolved declaring owner");
        if (isStatic) receiver = (TypeNode.Fqn)CloseStaticOwner(receiver, definition);

        var flags = BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic
            | (isStatic ? BindingFlags.Static : BindingFlags.Instance);
        FieldInfo selected = null;
        // The receiver can be the derived view on a projected inherited field.
        // Search its base edges for this key, never for a spelling or storage kind.
        for (var view = definition; view != null && selected == null; view = view.BaseType)
            selected = ClrDeclarationMatching.SafeDef(view).GetFields(flags).SingleOrDefault(field =>
                (field.IsPublic || field.IsFamily || field.IsFamilyOrAssembly) && refs.MatchesNativeField(field, key));
        if (selected == null)
            throw new InvalidOperationException($"The selected CLR field is absent from '{receiver.Name}'");
        var reference = BirMemberReference.FromPhysical(
            ClrMemberReferences.FieldRefOf(refs, null, selected, definition, receiver.Args));
        ClrMemberResolution.StampSelectedField(node, ClrMemberResolution.ExactDeclaringOwner(reference), reference);
        switch (node)
        {
            case BirFieldGet field: field.NativeFieldKey = default; field.CompanionCall = default; break;
            case BirFieldSetExpression field: field.NativeFieldKey = default; field.CompanionCall = default; break;
            case BirSetField field: field.NativeFieldKey = default; break;
            case BirStaticFieldGet field: field.NativeFieldKey = default; field.CompanionCall = default; break;
            case BirStaticFieldSet field: field.NativeFieldKey = default; field.CompanionCall = default; break;
        }
        return true;
    }
}
