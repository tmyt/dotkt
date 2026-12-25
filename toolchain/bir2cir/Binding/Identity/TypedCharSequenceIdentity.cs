using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using DotKt.Toolchain;

// Select nominal operation slots before materializing the shared interface.
// The original Kotlin classifier and override lineage remain source facts.
static class TypedCharSequenceIdentity
{
    internal static void ApplyAll(IReadOnlyList<BirFileDeclaration> roots, ReferenceMetadataIndex references = null,
        SupertypeGraph.NullableEdgeProjections edges = null)
    {
        var sourceSlots = roots.SelectMany(root => root.Types.OrEmpty())
            .Where(type => type.Name.OrDefault() == "kotlin.CharSequence")
            .SelectMany(type => type.Methods.OrEmpty()).Where(method => method.DeclarationId.HasValue)
            .ToDictionary(method => method.DeclarationId.Value, method => method.PropertyName.OrDefault()
                ?? method.DeclarationSourceName.OrDefault() ?? method.Name.OrDefault(), StringComparer.Ordinal);
        string ProjectSlot(TypeNode type, string identity)
        {
            if (identity == null || type is not TypeNode.Fqn owner || !IsKotlinCharSequence(owner)) return null;
            var role = sourceSlots.GetValueOrDefault(identity)
                ?? references?.SelectedSourceMemberName(identity, "kotlin.CharSequence");
            return role is "length" or "get" or "subSequence" ? SharedSyntheticSynthesis.CharSequenceSlotId(role) : null;
        }
        TypeNode Project(TypeNode type) => RewriteType(type, references);
        bool Changed(string owner, TypeNode type)
        {
            if (type == null) return false;
            var projected = Project(type);
            if (TypeNodeDataEquality.Equal(type, projected)) return false;
            if (type is TypeNode.Fqn source && projected is TypeNode.Fqn physical)
                edges?.Record(owner, source, physical);
            return true;
        }
        void Walk(BirGraphValue node)
        {
            if (node is IBirExecutablePayload) return;
            if (node is IBirTypeDeclaration owner && owner.Kind.OrDefault() is "class" or "interface" or "struct" or "enum")
            {
                var prior = NullableRepresentationViews.TypeFacts(node) ?? SourceTypeFacts.Empty;
                var current = prior.Merge(Changed(owner.Name.Value, owner.Base.OrDefault())
                    ? BirGraphValue.CopyType(owner.Base.Value) : null,
                    owner.Interfaces.OrEmpty(), null, type => Changed(owner.Name.Value, type));
                if (current != prior) NullableRepresentationViews.SetTypeFacts(node, current);
            }
            if (node is BirCallInstance call
                && ProjectSlot(call.OwnerType.OrDefault(), call.DeclarationId.OrDefault()) is { } callSlot)
                call.Target = call.Target.WithDeclarationId(callSlot);
            if (node is BirCallableReferenceTarget { Kind.Value: "kotlinMethod" } target
                && ProjectSlot(target.Owner.OrDefault(), target.DeclarationId.OrDefault()) is { } referenceSlot)
                target.DeclarationId = referenceSlot;
            // Retain the Kotlin lineage separately from the physical slot. Consumers need not recover
            // the role from the spelling after the owner has been rewritten to the canonical TypeDef.
            if (node is BirOverride edge && edge.Owner.OrDefault() is TypeNode.Fqn application)
            {
                if (ProjectSlot(application, edge.DeclarationId.OrDefault()) is { } overrideSlot)
                    edge.PhysicalDeclarationId = overrideSlot;
                if (edges != null && !TypeNodeDataEquality.Equal(application, Project(application)))
                    edge.SourceOverrideApplication ??= application;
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

    internal static bool IsStdlibScope(string scope) => scope == null || ManagedReferenceCatalog.PhysicalAssemblyName(scope)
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
