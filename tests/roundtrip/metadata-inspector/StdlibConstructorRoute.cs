extern alias BirBackend;

using DotKt.Bir;
using Body = BirBackend::DotKt.Bir.Lowering;

internal static class StdlibConstructorRoute
{
    internal static bool Binds(BirBackend::ReferenceMetadataIndex refs, TypeNode.Fqn owner, string id, bool delegation)
    {
        var selected = refs.SelectedReferenceConstructor(owner, id);
        // These selected builtins allocate arrays, not CLR objects with constructor rows.
        if (BirBackend::AliasHelperHoist.IsNativeArrayOwner(owner.Name)) return true;
        var alias = refs.IsAliasedOwner(owner);
        if (!alias && refs.UnsignedView(owner)?.ConstructorId != id) return false;

        var ownerArguments = refs.AliasTargetArguments(owner);
        var source = refs.ReferencedKotlinConstructorSourceSlots(owner, id);
        var terminal = source.Select(slot => BirBackend::SupertypeGraph.SubstOwnerTvs(slot, ownerArguments)).ToArray();
        if (alias && refs.SelectedAliasConstructorAdapter(owner, id) is { } adapter)
        {
            if (adapter.Parameters.Value.Length != source.Length)
                throw new InvalidOperationException("The selected constructor's adapter has a different source arity");
            terminal = BirBackend::AliasConstructorDelegationExpansion.Specialize(adapter, ownerArguments).TerminalSignature.Value;
        }

        // Only the argument slots are needed here. The compiler selects and adapts
        // the terminal operand; the checker does not select a CLR overload itself.
        var construction = new Body.BirNew {
            Type = owner, ConstructorDeclarationId = id, ArgTypes = terminal,
            Args = terminal.Select(type => (Body.IBirExpression)new Body.BirLocal {
                Binding = new Body.BirLocalBinding(), Sty = type,
            }).ToArray(),
        };
        if (delegation)
            return !selected.DeclaringType!.IsSealed && alias
                && refs.PhysicalOwnerDefinition(owner) is { IsSealed: false, IsValueType: false, IsInterface: false }
                && BirBackend::ClrMemberResolution.AliasConstructorKey(refs, owner, terminal) != null;
        return !selected.DeclaringType!.IsAbstract
            && (BirBackend::MemberCallSubstitution.TerminalAliasConstructorKey(refs, construction, currentFrames: false) != null
                || BirBackend::MemberCallSubstitution.TransformNew(construction, refs) != null);
    }
}
