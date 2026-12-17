using DotKt.Bir;

static partial class FBoundStarProjectionErasure
{
    internal sealed record CarrierRealizationContinuation(IReadOnlyDictionary<string, string> LocalOwners,
        IReadOnlyList<ProjectedStorageOwner> ProjectedStorage,
        IReadOnlyDictionary<string, (TypeNode.Fqn Owner, MethodDefinitionIdentity Definition)> ProjectedInnerFactories,
        GenericRepresentationPolicy Values);

    // Later physical owners need the chosen carriers and slot links, not ended
    // source declarations or another mutable projection of their signatures.
    internal static CarrierRealizationContinuation CompleteRealization(CarrierRealizationContext context)
    {
        context.Demand.CompleteSourceLifetime();
        context.Surface.Signatures.CompleteSourceLifetime();
        OwnerConstrainedMethodLowering.CompleteMethodPreparation(context.Bindings, context.References);
        var result = new CarrierRealizationContinuation(context.Owners.Values.Where(owner => owner.Needed)
            .ToDictionary(owner => owner.Name, owner => owner.ErasedName, StringComparer.Ordinal), context.ProjectedStorage.ToArray(),
            context.Declarations.ProjectedInnerFactories.ToDictionary(row => row.Key,
                row => (row.Value.Owner, RuntimeMethodDefinitions.IdentityOf(row.Value switch {
                    ProjectedInnerEntry.Local local => local.Slot,
                    ProjectedInnerEntry.Managed managed => managed.Contract.Slot,
                    _ => throw new InvalidOperationException("Only local factories can own a projected bridge"),
                })), StringComparer.Ordinal), context.Values);
        context.Declarations.ReleaseSourceRows();
        return result;
    }
}
