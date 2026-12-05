using DotKt.Bir;
using System.Reflection;
using static ReferenceMetadataReader;

sealed partial class ReferenceMetadataIndex
{
    static string CarrierKey(string name) => StripGenericArity(DottedFqn(name));

    // Carrier relations are facts of the selected Kotlin declaration. A
    // scope-bearing owner never consults another assembly's relation.
    string CarrierFactScope(TypeNode.Fqn owner)
    {
        var scope = owner.DeclarationAssembly;
        return scope != null && _compileRefs.TryGet(new AssemblyName { Name = scope }, out var reference)
            ? reference.Identity.Name : scope;
    }

    bool TryCarrier(ScopedOwnerFacts<string> index, TypeNode.Fqn owner, out TypeNode.Fqn carrier)
    {
        carrier = null;
        if (!index.TryGetValue(CarrierKey(owner.Name), CarrierFactScope(owner), out var producer, out var name))
            return false;
        carrier = CarrierAt(producer, name);
        return true;
    }

    // A relation's target belongs to the producer of the selected row, not to
    // the incoming spelling. Keep the Kotlin scope until physical lowering.
    static TypeNode.Fqn CarrierAt(string producer, string name) => new(name) {
        KotlinAssembly = producer,
    };

    internal bool TryGenericStaticCarrier(TypeNode.Fqn owner, out TypeNode.Fqn carrier) =>
        TryCarrier(_genericStaticCarrierBySemanticOwner, owner, out carrier);

    internal bool TryDeclaredGenericStaticCarrier(TypeNode.Fqn owner, out TypeNode.Fqn carrier) =>
        TryCarrier(_genericStaticCarriers, owner, out carrier);

    internal bool TryCompanionPhysicalOwner(TypeNode.Fqn owner, out TypeNode.Fqn carrier) =>
        TryCarrier(_companionPhysicalOwnerBySemanticType, owner, out carrier);

    internal bool TryCompanionCarrierByPhysicalOwner(TypeNode.Fqn owner, out TypeNode.Fqn carrier) =>
        TryCarrier(_companionCarrierByPhysicalOwner, owner, out carrier);

    internal bool TryCompanionSemanticOwner(TypeNode.Fqn carrier, out TypeNode.Fqn owner) =>
        TryCarrier(_semanticOwnerByCompanionCarrier, carrier, out owner);

    internal bool TryCompanionIsStatic(TypeNode.Fqn owner, out bool isStatic) =>
        _companionStaticByPhysicalOwner.TryGetValue(
            CarrierKey(owner.Name), CarrierFactScope(owner), out _, out isStatic);

    internal bool TryCompanionAccessor(TypeNode.Fqn owner, string member, out TypeNode.Fqn carrier)
    {
        carrier = null;
        var scope = CarrierFactScope(owner);
        var key = CarrierKey(owner.Name);
        if (!_companionSourceNameByPhysicalOwner.TryGetValue(key, scope, out var scopeOfName, out var sourceName)
            || member != sourceName
            || !_companionCarrierByPhysicalOwner.TryGetValue(key, scopeOfName, out var producer, out var name))
            return false;
        carrier = CarrierAt(producer, name);
        return true;
    }

    internal bool TryCompanionMetadataCarrier(TypeNode.Fqn owner, out TypeNode.Fqn carrier)
    {
        carrier = null;
        if (!_companionSemanticTypeByPhysicalOwner.TryGetValue(
                CarrierKey(owner.Name), CarrierFactScope(owner), out var scope, out var semantic)
            || !_companionPhysicalOwnerBySemanticType.TryGetValue(semantic, scope, out var producer, out var name))
            return false;
        carrier = CarrierAt(producer, name);
        return true;
    }
}
