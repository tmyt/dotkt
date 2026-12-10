using DotKt.Bir;
using DotKt.Bir.Lowering;

// Every companion has one non-generic carrier and exactly one self-typed $INSTANCE. A companion whose physical
// owner has generic slots is hoisted, so closed owner instantiations do not multiply the Kotlin singleton.
static partial class CompanionRepresentationLowering
{
    internal const string HoistedMarker = "$companion$";

    internal sealed record Association(
        string OwnerName, string KotlinOwnerName, string SemanticName,
        string SourceName, string Visibility, string PhysicalName, bool Hoisted, BirFieldDeclaration Singleton);
    public sealed class LocalIndex
    {
        internal LocalIndex(IReadOnlyList<Association> associations) => Associations = associations;
        internal IReadOnlyList<Association> Associations { get; }
    }

    // Before a splice only the selected declaration owner is bound; values remain the later BindUses decision.
    public static void BindSpliceUses(BirFileDeclaration root, ReferenceMetadataIndex refs)
        => root.Visit(node => {
            if (node is BirCallInline call && call.Owner.OrDefault() is TypeNode.Fqn owner
                && refs.TryCompanionPhysicalOwner(owner, out var physicalOwner))
                call.Owner = physicalOwner;
        });

    sealed record UseRepresentation(string SemanticType, TypeNode.Fqn Carrier);

    static UseRepresentation ResolveUse(
        BirCompanionValue value, IReadOnlyList<Association> local, ReferenceMetadataIndex refs, bool bindExternal)
    {
        var semantic = value.CompanionType.OrDefault() as TypeNode.Fqn;
        if (semantic is { DeclarationAssembly: null })
        {
            var association = local.SingleOrDefault(a => a.SemanticName == semantic.Name);
            if (association != null) return new(association.SemanticName, new TypeNode.Fqn(association.PhysicalName));
        }
        if (!bindExternal) return null;
        if (semantic != null && (refs.TryCompanionPhysicalOwner(semantic, out var selectedCarrier)
                || refs.TryCompanionMetadataCarrier(semantic, out selectedCarrier)))
            return new(semantic.Name, selectedCarrier);
        if (value.OwnerType.OrDefault() is not TypeNode.Fqn physicalOwner) return null;
        if (semantic?.DeclarationAssembly is { } scope && physicalOwner.DeclarationAssembly != scope) return null;
        return refs.TryCompanionMetadataCarrier(physicalOwner, out var carrier)
                || refs.TryCompanionCarrierByPhysicalOwner(physicalOwner, out carrier)
            ? new(semantic?.Name, carrier) : null;
    }

    // The marker is the producer's scoped classifier: an unscoped marker names a companion of this module. As a type
    // reference it follows that companion's placement, so it may already name the placed physical declaration.
    static UseRepresentation ResolveMarker(TypeNode.Fqn marker, IReadOnlyList<Association> local, ReferenceMetadataIndex refs, bool bindExternal)
    {
        if (marker.DeclarationAssembly == null)
        {
            var association = local.SingleOrDefault(a => IsCompanionMemberOwner(marker.Name, a));
            if (association != null) return new(association.SemanticName, new TypeNode.Fqn(association.PhysicalName));
        }
        if (!bindExternal) return null;
        if (refs.TryCompanionPhysicalOwner(marker, out var selected)) return new(marker.Name, selected);
        return refs.TryCompanionSemanticType(marker, out var semantic)
            && refs.TryCompanionPhysicalOwner(semantic, out var carrier)
            ? new(semantic.Name, carrier) : null;
    }

    static bool SameCompanionMemberOwner(TypeNode.Fqn owner, UseRepresentation representation, ReferenceMetadataIndex refs) =>
        owner == representation.Carrier
        || ((refs.TryCompanionPhysicalOwner(owner, out var selected)
                || refs.TryCompanionMetadataCarrier(owner, out selected))
            && selected == representation.Carrier);
    static bool IsCompanionMemberOwner(string owner, Association association) =>
        owner == association.SemanticName || owner == association.PhysicalName;

}
