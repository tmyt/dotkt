namespace DotKt.Build;

// The state owner may veto a selected edit; a group position or generated
// integer must never decide which Kotlin declaration a method implements.
internal static class EditAdmission
{
    internal static bool AllowsRecreation(EditImage before, EditImage after, SourceMap map, string creator, out string? reason)
    {
        reason = null;
        if (before.StructuralEdits == after.StructuralEdits && after.StructuralEdits == StructuralEditPolicy.NoPlugins)
            return true;
        reason = $"The callback recreation cannot preserve the creator's state groups in {map.After.Path} at {creator}.";
        if (before.StructuralEdits != StructuralEditPolicy.Grouped || after.StructuralEdits != before.StructuralEdits)
            return false;
        // Structural replacements have already passed Allows. An extra outer
        // creator needs separate evidence that its live groups stay in place.
        if (map.Links.Any(l => l.Owner == creator) ||
            map.Before.Bodies.FirstOrDefault(b => b.OwnerPath == map.Previous(creator))?.GeneratedIntArguments is { } old &&
            map.After.Bodies.FirstOrDefault(b => b.OwnerPath == creator)?.GeneratedIntArguments is { } next &&
            old.AsSpan().SequenceEqual(next))
        {
            reason = null;
            return true;
        }
        return false;
    }

    internal static bool Allows(EditImage before, EditImage after, SourceMap map, out string? reason)
    {
        reason = null;
        if (!map.Structural) return true;
        if (before.StructuralEdits == StructuralEditPolicy.Unsupported || before.StructuralEdits != after.StructuralEdits)
        {
            reason = "Structural edits require a compilation profile that isolates plugin-managed state.";
            return false;
        }
        if (before.StructuralEdits != StructuralEditPolicy.Grouped) return true;

        reason = $"The edit cannot preserve the existing state groups in {map.After.Path}.";
        if (map.Links.Any(l => !l.Terminal)) return false;
        var edits = map.Links.Where(l => l.Reason == SourceMap.Evidence.BlockMember &&
            (l.Before == null || l.After == null)).ToLookup(l => l.Owner);
        foreach (var header in map.Links.Where(l => l.Reason == SourceMap.Evidence.ContentHeader))
            if (!edits.Contains(header.After!)) return false;
        foreach (var owner in map.Links.Select(l => l.Owner).Distinct())
        {
            string? prior = map.Previous(owner);
            if (map.Before.Bodies.FirstOrDefault(b => b.OwnerPath == prior)?.GeneratedIntArguments is not { } x ||
                map.After.Bodies.FirstOrDefault(b => b.OwnerPath == owner)?.GeneratedIntArguments is not { } y) return false;
            bool formal = map.Links.Any(l => l.Owner == owner && l.Reason == SourceMap.Evidence.FormalArgument);
            bool grows = edits[owner].Any(l => l.Before == null) || formal && x.Length < y.Length;
            bool shrinks = edits[owner].Any(l => l.After == null) || formal && y.Length < x.Length;
            if (!grows && !shrinks)
            {
                if (!x.AsSpan().SequenceEqual(y)) return false;
                continue;
            }
            // A replaced suffix can itself contribute arguments on either
            // side of the change. The conserved part must still be intact:
            // no substitutions, reordering or multiple gaps in this vector.
            bool replacesSuffix = formal || map.Links.Any(l => l.Owner == owner && l.Reason == SourceMap.Evidence.WrittenOperand);
            ReadOnlySpan<int> smaller = grows ? x : y, larger = grows ? y : x;
            if (larger.Length < smaller.Length) return false;
            int common = larger.CommonPrefixLength(smaller);
            if (common != smaller.Length && (!replacesSuffix || !larger.EndsWith(smaller[common..]))) return false;
        }
        reason = null;
        return true;
    }
}
