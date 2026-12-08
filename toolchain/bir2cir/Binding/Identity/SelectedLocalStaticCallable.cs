using DotKt.Bir;
using DotKt.Bir.Lowering;

// An authored ID names a local static declaration only when the edge has not
// selected an external operand or been scoped to a different producer.
static class SelectedLocalStaticCallable
{
    internal static string Id(BirGraphValue use) => use switch {
        BirNewDelegate target when !target.MemberRef.HasValue && IsLocalOwner(target.CalleeOwner.OrDefault())
            => target.DeclarationId.OrDefault(),
        BirCallStatic target when !target.MemberRef.HasValue && !target.ExternalMember.HasValue && !target.NativeMethodKey.HasValue
            && IsLocalOwner(target.CalleeOwner.OrDefault()) && IsLocalOwner(target.Owner.OrDefault()) && IsLocalOwner(target.OwnerType.OrDefault())
            => target.DeclarationId.OrDefault(),
        _ => null,
    };

    internal static bool IsLocalOwner(TypeNode owner) => owner is not TypeNode.Fqn { DeclarationAssembly: not null }
        and not TypeNode.Fqn { ProducerRelative: true };
}
