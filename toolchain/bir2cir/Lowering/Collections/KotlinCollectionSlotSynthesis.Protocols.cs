using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class KotlinCollectionSlotSynthesis
{
    internal readonly record struct ProtocolSelection(Slot Role, TypeNode.Fqn Owner, string Identity);

    internal sealed class ProtocolDeclarations
    {
        readonly ReferenceMetadataIndex refs;
        readonly Dictionary<string, (TypeNode.Fqn Owner, Slot Role)> byIdentity = new(StringComparer.Ordinal);

        internal ProtocolDeclarations(ReferenceMetadataIndex refs)
        {
            this.refs = refs;
            foreach (var role in Slots)
                if (refs.StdlibSourceProtocolDeclaration(role.DeclaringInterface, role.DeclaringArity,
                    role.Member, role.Arity, role.Kind == "getter") is { } declaration)
                    byIdentity.Add(declaration.Identity, (declaration.Owner, role));
        }

        bool MatchesOwner(TypeNode.Fqn expected, TypeNode.Fqn application) =>
            application.ProducerRelative != true
            && (refs.SameNominalTypeDefinition(expected, application)
                || refs.IsSelectedStdlibVocabulary(application with { Args = expected.Args }, expected));

        internal ProtocolSelection? Select(TypeNode owner, string identity) => owner is TypeNode.Fqn application
            && identity != null && byIdentity.TryGetValue(identity, out var declared)
            && MatchesOwner(declared.Owner, application) ? new(declared.Role, application, identity) : null;

        internal IEnumerable<ProtocolSelection> Reached(IEnumerable<BirOverride> overrides)
        {
            foreach (var edge in overrides)
            {
                // This is Kotlin protocol membership, not physical slot selection.
                // Retain a genuine protocol ancestor even behind an intervening declaration.
                if (Select(edge.Owner.OrDefault(), edge.DeclarationId.OrDefault()) is { } direct) yield return direct;
                foreach (var target in edge.InheritedTargets.OrEmpty())
                    if (Select(target.Owner.OrDefault(), target.DeclarationId.OrDefault()) is { } inherited) yield return inherited;
            }
        }

        internal bool IsMapContractOwner(TypeNode.Fqn owner) =>
            byIdentity.Values.Any(selected => IsMapRole(selected.Role) && MatchesOwner(selected.Owner, owner));
    }

    internal static bool IsMapRole(Slot role) => role.DeclaringInterface is Map or MutableMap;

    internal static bool IsSupplemental(Slot role) => IsMapRole(role)
        || role.DeclaringInterface == MutableList && role.EraseReturn
        || role.DeclaringInterface == MutableCollection && role.Member == "add";

    internal static ProtocolSelection? ErasedQuery(ReferenceMetadataIndex refs, IEnumerable<BirOverride> overrides)
        => refs?.CollectionProtocols.Reached(overrides)
            .Where(selected => selected.Role.Parameters.Contains(ParameterCarrier.ErasedValue))
            .Select(selected => (ProtocolSelection?)selected).FirstOrDefault();
}
