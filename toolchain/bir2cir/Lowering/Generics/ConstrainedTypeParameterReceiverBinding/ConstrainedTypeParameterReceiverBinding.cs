using DotKt.Bir;

// Dispatch on a type-parameter receiver is chosen in two physical phases.
// CloseOpenOwners first closes the receiver's direct constraint so inherited
// owner binding can select the member's constructed declaring owner. ApplyAll
// then authors constrained dispatch or the explicit conversion required when
// that source proof was erased from the CLR declaration. Both phases run after
// suspend lowering, over the current declaration-owned physical frames.
//
// Resolved CLR properties have a later narrow phase: only member resolution
// knows whether the selected member is an accessor or a field. Virtual accessors
// can use constrained dispatch; nonvirtual class accessors require conversion.
// A missing/ambiguous construction is never guessed from a physical name.
static partial class ConstrainedTypeParameterReceiverBinding
{
    static TypeNode.Fqn ProjectedForeignConstraint(TypeNode.Fqn source, ReferenceMetadataIndex refs)
    {
        if (source?.Args is not { Length: > 0 } args || !args.Any(ContainsProjection) || refs == null) return null;
        return ForeignStarProjectionBinding.IsForeignStarType(source, refs) ? source : null;
    }

    static bool ContainsProjection(TypeNode type) => type switch
    {
        TypeNode.Star or TypeNode.Projection => true,
        TypeNode.Fqn { Args: { } args } => args.Any(ContainsProjection),
        TypeNode.Nullable n => ContainsProjection(n.Of),
        TypeNode.Oblivious o => ContainsProjection(o.Of),
        TypeNode.Array a => ContainsProjection(a.Elem),
        TypeNode.ByRef b => ContainsProjection(b.Of),
        TypeNode.Ptr p => ContainsProjection(p.Of),
        TypeNode.Mod m => ContainsProjection(m.M) || ContainsProjection(m.Of),
        TypeNode.Fn fn => ContainsProjection(fn.Ret) || fn.DelegateParams.Any(ContainsProjection)
            || fn.Ctx?.Any(ContainsProjection) == true,
        _ => false,
    };

    // A bare current local generic owner remains open. A bare nongeneric or
    // referenced owner has no missing construction for this pass to recover.
    static TypeNode.Fqn ClosedOwner(TypeNode.Fqn owner, Dictionary<string, int> arity)
        => owner.Args == null && owner.DeclarationAssembly == null
            && arity.TryGetValue(owner.Name, out var count) && count > 0 ? null : owner;

    // Constraint routes retain provenance through TV edges. Uniqueness, not
    // first/last encounter, decides whether one source proof selects the owner.
    static TypeNode.Fqn ConstraintAt(TypeNode.Tv variable, TypeNode.Fqn selectedOwner,
        IReadOnlyList<ConstraintSlot> owner, IReadOnlyList<ConstraintSlot> method, out bool erased,
        ReferenceMetadataIndex refs = null)
    {
        erased = false;
        var matches = ConstraintDeclarations(variable, owner, method)
            .Where(candidate => DenotesConstraintOwner(candidate.Constraint, selectedOwner, refs)).ToList();
        if (selectedOwner.Args is { } arguments)
        {
            var exact = matches.Where(candidate => candidate.Constraint.Args is { } boundArguments
                && boundArguments.Length == arguments.Length && boundArguments.Zip(arguments, TypeNodeDataEquality.Equal).All(equal => equal)).ToList();
            // A recorded erased constraint can describe the receiver before its
            // construction was projected. An unrelated closed retained bound cannot.
            matches = exact.Count > 0 ? exact : matches.Where(candidate => candidate.Erased || candidate.Constraint.Args == null).ToList();
        }
        if (matches.Count != 1) return null;
        erased = matches[0].Erased;
        return matches[0].Constraint;
    }

    static bool DenotesConstraintOwner(TypeNode.Fqn constraint, TypeNode.Fqn selected, ReferenceMetadataIndex refs)
    {
        if ((constraint.ProducerRelative == true) != (selected.ProducerRelative == true)) return false;
        if (constraint.Name == selected.Name && string.Equals(constraint.DeclarationAssembly, selected.DeclarationAssembly,
            StringComparison.OrdinalIgnoreCase)) return true;
        if (refs == null || constraint.ProducerRelative == true) return false;
        if (refs.SameNominalTypeDefinition(constraint, selected)) return true;
        if (refs.IsSelectedStdlibVocabulary(constraint, selected)
            || refs.IsSelectedStdlibVocabulary(selected, constraint)) return true;
        // A semantic alias may implement dispatch on a native TypeDef. Cross
        // that boundary only through its actual projection, never a name match
        // between two independently selected Kotlin declarations.
        if (selected.KotlinAssembly != null || refs.ResolveNetType(selected) is not { } target) return false;
        if (refs.TryResolveClrOwner(constraint, out _, out _)) return refs.ResolveForeignProjectionType(constraint) == target;
        return constraint.DeclarationAssembly == null && refs.ResolveNetType(constraint) == target;
    }

}
