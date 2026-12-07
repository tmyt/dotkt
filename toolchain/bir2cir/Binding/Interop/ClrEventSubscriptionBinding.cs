using DotKt.Bir;

// Source forwarding and live handle construction use the same declaration-space
// substitution. An absent application leaves its authored physical TV in place.
static partial class ClrEventSubscriptionBinding
{
    static TypeNode SubstituteTypeVariables(TypeNode type, TypeNode[] ownerArgs) =>
        SupertypeGraph.SubstOwnerTvs(type, ownerArgs ?? []);
}
