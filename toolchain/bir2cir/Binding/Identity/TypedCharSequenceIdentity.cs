using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using DotKt.Toolchain;

// This is the source identity selection, not CharSequence's later optional string representation.
// Declaration names and frozen source facts stay Kotlin; all structured use-site references use the bridge.
// Run before module implementer detection, CharSeqStringLowering and synthetic
// interface materialization so all three consume the same selected identity.
static class TypedCharSequenceIdentity
{
    internal static void ApplyAll(IReadOnlyList<BirFileDeclaration> roots, ReferenceMetadataIndex references = null)
    {
        var sourceSlots = roots.SelectMany(root => root.Types.OrEmpty())
            .Where(type => type.Name.OrDefault() == "kotlin.CharSequence")
            .SelectMany(type => type.Methods.OrEmpty()).Where(method => method.DeclarationId.HasValue)
            .ToDictionary(method => method.DeclarationId.Value, method => method.PropertyName.OrDefault()
                ?? method.DeclarationSourceName.OrDefault() ?? method.Name.OrDefault(), StringComparer.Ordinal);
        TypeNode Project(TypeNode type) => RewriteType(type, references);
        TypeNode Changed(TypeNode type) => type != null && !TypeNodeDataEquality.Equal(type, Project(type))
            ? BirGraphValue.CopyType(type) : null;
        void Walk(BirGraphValue node)
        {
            if (node is IBirExecutablePayload) return;
            if (node is IBirTypeDeclaration owner && owner.Kind.OrDefault() is "class" or "interface" or "struct" or "enum")
            {
                var baseType = Changed(owner.Base.OrDefault());
                var interfaces = owner.Interfaces.OrEmpty().Select(Changed).Where(type => type != null).ToArray();
                if (baseType != null || interfaces.Length != 0)
                    NullableRepresentationViews.SetTypeFacts(node,
                        (NullableRepresentationViews.TypeFacts(node) ?? SourceTypeFacts.Empty).Merge(baseType, interfaces, null));
            }
            if (node is BirCallInstance call && call.OwnerType.OrDefault() is TypeNode.Fqn ownerType
                && IsKotlinCharSequence(ownerType)
                && call.DeclarationId.OrDefault() is { } identity)
            {
                var slot = sourceSlots.GetValueOrDefault(identity)
                    ?? references?.SelectedSourceMemberName(identity, "kotlin.CharSequence");
                // Translate the selected Kotlin declaration to the role that
                // the canonical interface publishes in both compiler images.
                if (slot is "length" or "get" or "subSequence")
                    call.DeclarationId = SharedSyntheticSynthesis.CharSequenceSlotId(slot);
            }
            node.RewriteTypeFieldsInPlace(Project);
            node.VisitChildren(Walk);
        }
        foreach (var root in roots) Walk(root);
    }

    internal static bool IsKotlinCharSequence(TypeNode.Fqn type) =>
        type.Name == "kotlin.CharSequence" && type.Assembly == null && IsStdlibScope(type.KotlinAssembly);

    internal static bool IsPhysicalCharSequence(TypeNode.Fqn type) =>
        type.Name == SharedSyntheticSynthesis.CharSeq && IsStdlibScope(type.DeclarationAssembly);

    static bool IsStdlibScope(string scope) => scope == null || ManagedReferenceCatalog.PhysicalAssemblyName(scope)
        == ManagedReferenceCatalog.StdlibAssemblyName(metadataBuild: false);

    internal static TypeNode RewriteType(TypeNode type, ReferenceMetadataIndex references = null) => SourceDeclarationSignature.RewriteType(type,
        value => IsKotlinCharSequence(value) ? value with {
            Name = SharedSyntheticSynthesis.CharSeq,
            Assembly = references?.CharSequenceRepresentation.Assembly,
            KotlinAssembly = references == null ? value.KotlinAssembly : null,
            // Inline type arguments can reach typeOf after the bridge has been selected.
            // The bridge is the binding name, not a new Kotlin classifier.
            Classifier = value.Classifier ?? new TypeNode.SourceClassifier("kotlin", [], "CharSequence"),
        } : value);
}
