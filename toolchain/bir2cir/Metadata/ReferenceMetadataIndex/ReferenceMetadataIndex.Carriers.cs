using DotKt.Bir;
using static ReferenceMetadataReader;

sealed partial class ReferenceMetadataIndex
{
    static string CarrierKey(string name) => StripGenericArity(DottedFqn(name));

    // Carrier relations are facts of the selected Kotlin declaration. A
    // scope-bearing owner never consults another assembly's relation.
    static bool TryCarrier(ScopedOwnerFacts<string> index, TypeNode.Fqn owner, out TypeNode.Fqn carrier)
    {
        carrier = null;
        if (!index.TryGetValue(CarrierKey(owner.Name), owner.DeclarationAssembly, out _, out var name))
            return false;
        carrier = CarrierAt(owner, name);
        return true;
    }

    static TypeNode.Fqn CarrierAt(TypeNode.Fqn owner, string name) => new(name) {
        KotlinAssembly = owner.DeclarationAssembly,
    };

    internal bool TryGenericStaticCarrier(TypeNode.Fqn owner, out TypeNode.Fqn carrier) =>
        TryCarrier(_genericStaticCarrierBySemanticOwner, owner, out carrier);

    internal bool TryCompanionPhysicalOwner(TypeNode.Fqn owner, out TypeNode.Fqn carrier) =>
        TryCarrier(_companionPhysicalOwnerBySemanticType, owner, out carrier);

    internal bool TryCompanionCarrierByPhysicalOwner(TypeNode.Fqn owner, out TypeNode.Fqn carrier) =>
        TryCarrier(_companionCarrierByPhysicalOwner, owner, out carrier);

    internal bool TryCompanionSemanticOwner(TypeNode.Fqn carrier, out TypeNode.Fqn owner) =>
        TryCarrier(_semanticOwnerByCompanionCarrier, carrier, out owner);

    internal bool TryCompanionIsStatic(TypeNode.Fqn owner, out bool isStatic) =>
        _companionStaticByPhysicalOwner.TryGetValue(
            CarrierKey(owner.Name), owner.DeclarationAssembly, out _, out isStatic);

    internal bool TryCompanionAccessor(TypeNode.Fqn owner, string member, out TypeNode.Fqn carrier)
    {
        carrier = null;
        var scope = owner.DeclarationAssembly;
        var key = CarrierKey(owner.Name);
        if (!_companionSourceNameByPhysicalOwner.TryGetValue(key, scope, out var scopeOfName, out var sourceName)
            || member != sourceName
            || !_companionCarrierByPhysicalOwner.TryGetValue(key, scopeOfName, out _, out var name))
            return false;
        carrier = CarrierAt(owner, name);
        return true;
    }

    internal bool TryCompanionMetadataCarrier(TypeNode.Fqn owner, out TypeNode.Fqn carrier)
    {
        carrier = null;
        if (!_companionSemanticTypeByPhysicalOwner.TryGetValue(
                CarrierKey(owner.Name), owner.DeclarationAssembly, out var scope, out var semantic)
            || !_companionPhysicalOwnerBySemanticType.TryGetValue(semantic, scope, out _, out var name))
            return false;
        carrier = CarrierAt(owner, name);
        return true;
    }
}
