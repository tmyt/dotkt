using System.Reflection;
using DotKt.Bir;

static partial class ClrMemberResolution
{
    const string SpreadOwner = "System.Collections.Generic.List";
    const string NullableFqn = "System.Nullable";

    static InvalidOperationException Missing(string owner, string member) =>
        new($"bir2cir: '{owner}.{member}' does not resolve to one declaration for spreadConcat");

    // Shared by final native storage binding and already-authored Unit reads.
    static MemberRefNode StaticFieldReference(IReadOnlySet<string> bindingLocalTypes, ReferenceMetadataIndex bindingReferences, TypeNode.Fqn owner, string name,
        bool metadataBuild = false)
    {
        // A type this compilation emits keeps the local axis (#395) and must not be given an external identity,
        // even though the reference surface can answer for it: the stdlib runtime build compiles against a
        // PREVIOUS build of the assembly it is producing, so kotlin.text.HexFormat+$Companion resolved there and
        // was handed a reference to itself that the emitter's own universe then could not contain.
        if (owner.DeclarationAssembly == null && bindingLocalTypes.Contains(owner.Name)) return null;
        var open = ResolveOwnerType(owner, refs: bindingReferences);
        if (open == null) return null;
        var field = open.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
        if (field != null && !(field.IsPublic || field.IsFamily || field.IsFamilyOrAssembly)) field = null;
        return field == null ? null : metadataBuild
            ? ClrMemberReferences.MetadataDeclaration(bindingReferences, field,
                new TypeNode.Fqn(field.DeclaringType.FullName, owner.Args is { Length: > 0 } ? owner.Args : null))
            : ClrMemberReferences.FieldRefOf(bindingReferences, bindingLocalTypes, field, open, owner.Args ?? Array.Empty<TypeNode>());
    }

    static bool IsFunctionShape(TypeNode type) => type switch
    {
        TypeNode.Fn => true,
        TypeNode.Nullable n => IsFunctionShape(n.Of),
        TypeNode.Oblivious o => IsFunctionShape(o.Of),
        _ => false,
    };

}
