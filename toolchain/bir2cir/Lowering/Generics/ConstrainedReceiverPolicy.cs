using DotKt.Bir;

// Each phase supplies its own constraint frame; only decisions about its scalar entries are shared.
static class ConstrainedReceiverPolicy
{
    // Nullable/platform shells do not change the physical receiver variable.
    internal static TypeNode Peel(TypeNode type) => type switch {
        TypeNode.Oblivious value => Peel(value.Of),
        TypeNode.Nullable value => Peel(value.Of),
        _ => type,
    };

    internal static IEnumerable<(TypeNode.Fqn Constraint, bool Erased)> ConstraintDeclarations<TSlot>(
        TypeNode.Tv start, IReadOnlyList<TSlot> owner, IReadOnlyList<TSlot> method,
        Func<TSlot, (TypeNode[] Retained, TypeNode[] Erased)> bounds)
        => ConstraintDeclarations(start, variable =>
        {
            var frame = variable.Scope == "type" ? owner : variable.Scope == "method" ? method : null;
            return frame != null && variable.I >= 0 && variable.I < frame.Count ? bounds(frame[variable.I]) : default;
        });

    internal static IEnumerable<(TypeNode.Fqn Constraint, bool Erased)> ConstraintDeclarations(
        TypeNode.Tv start, Func<TypeNode.Tv, (IReadOnlyList<TypeNode> Retained, IReadOnlyList<TypeNode> Erased)> bounds)
    {
        var result = new List<(TypeNode.Fqn Constraint, bool Erased)>();
        var path = new HashSet<(string Scope, int Index)>();
        void Walk(TypeNode.Tv variable, bool erased)
        {
            var key = (variable.Scope, variable.I);
            if (!path.Add(key)) return;
            try
            {
                void Follow(IReadOnlyList<TypeNode> constraints, bool removed)
                {
                    if (constraints == null) return;
                    foreach (var constraint in constraints)
                        switch (Peel(constraint))
                        {
                            case TypeNode.Fqn named: result.Add((named, erased || removed)); break;
                            case TypeNode.Tv next: Walk(next, erased || removed); break;
                        }
                }
                var (retained, removedBounds) = bounds(variable);
                Follow(retained, false);
                Follow(removedBounds, true);
            }
            finally { path.Remove(key); }
        }
        Walk(start, false);
        return result.Distinct();
    }

    // The selected owner must be justified by one constraint route. Only an
    // erased route may describe a different source application of that owner.
    internal static TypeNode.Fqn SelectOwner(IEnumerable<(TypeNode.Fqn Constraint, bool Erased)> declarations,
        TypeNode.Fqn selectedOwner, out bool erased, ReferenceMetadataIndex refs)
    {
        erased = false;
        var matches = declarations.Where(candidate => DenotesOwner(candidate.Constraint, selectedOwner, refs)).ToList();
        if (selectedOwner.Args is { } arguments)
        {
            var exact = matches.Where(candidate => candidate.Constraint.Args is { } boundArguments
                && boundArguments.Length == arguments.Length && boundArguments.Zip(arguments, TypeNodeDataEquality.Equal).All(equal => equal)).ToList();
            matches = exact.Count > 0 ? exact : matches.Where(candidate => candidate.Erased || candidate.Constraint.Args == null).ToList();
        }
        if (matches.Count != 1) return null;
        erased = matches[0].Erased;
        return matches[0].Constraint;
    }

    static bool DenotesOwner(TypeNode.Fqn constraint, TypeNode.Fqn selected, ReferenceMetadataIndex refs)
    {
        if ((constraint.ProducerRelative == true) != (selected.ProducerRelative == true)) return false;
        if (constraint.Name == selected.Name && string.Equals(constraint.DeclarationAssembly, selected.DeclarationAssembly,
            StringComparison.OrdinalIgnoreCase)) return true;
        if (refs == null || constraint.ProducerRelative == true) return false;
        if (refs.SameNominalTypeDefinition(constraint, selected)) return true;
        if (refs.IsSelectedStdlibVocabulary(constraint, selected)
            || refs.IsSelectedStdlibVocabulary(selected, constraint)) return true;
        // Cross a semantic alias boundary only through its actual CLR TypeDef.
        if (selected.KotlinAssembly != null || refs.ResolveNetType(selected) is not { } target) return false;
        if (refs.TryResolveClrOwner(constraint, out _, out _)) return refs.ResolveForeignProjectionType(constraint) == target;
        return constraint.DeclarationAssembly == null && refs.ResolveNetType(constraint) == target;
    }

    internal static void RecordLocal(Dictionary<string, TypeNode> locals, HashSet<string> ambiguous, string name, TypeNode type)
    {
        if (name == null || type == null) return;
        if (locals.TryGetValue(name, out var previous) && previous != type)
        { ambiguous.Add(name); locals.Remove(name); }
        else if (!ambiguous.Contains(name)) locals[name] = type;
    }
}
