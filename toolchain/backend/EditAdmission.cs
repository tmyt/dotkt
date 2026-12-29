namespace DotKt.Build;

// The state owner may veto a selected edit; a group position or generated
// integer must never decide which Kotlin declaration a method implements.
internal static class EditAdmission
{
    internal static bool AllowsRecreation(EditImage before, EditImage after,
        IReadOnlyDictionary<string, SourceMap> maps, EditOccurrence creator, out string? reason)
    {
        reason = null;
        if (before.StructuralEdits == after.StructuralEdits && after.StructuralEdits == StructuralEditPolicy.NoPlugins)
            return true;
        reason = $"The callback recreation cannot preserve the creator's state groups in {creator.Document} at {creator.Path}.";
        if (before.StructuralEdits != StructuralEditPolicy.Grouped || after.StructuralEdits != before.StructuralEdits)
            return false;
        if (maps[creator.Document].Previous(creator) is not { } previous ||
            before.NonUniqueBodies.Values.Any(claims => claims.Contains(previous)) ||
            after.NonUniqueBodies.Values.Any(claims => claims.Contains(creator))) return false;
        // Replacing the physical creator also replaces every region spliced
        // into its body. A structural edit proves only the region it owns.
        var remaining = before.BodyOwners.Where(p => p.Value == previous).Select(p => p.Key).ToHashSet();
        foreach (var (site, owner) in after.BodyOwners)
        {
            if (owner != creator) continue;
            var map = maps[site.Document];
            if (map.Previous(site.Path) is not { } prior) continue; // Proven insertion by the source map.
            if (!remaining.Remove((site.Document, prior))) return false;
            if (map.Links.Any(l => l.Owner == site.Path)) continue; // Already admitted by Allows.
            if (map.Before.Bodies.FirstOrDefault(b => b.OwnerPath == prior)?.GeneratedIntArguments is not { } old ||
                map.After.Bodies.FirstOrDefault(b => b.OwnerPath == site.Path)?.GeneratedIntArguments is not { } next ||
                !old.AsSpan().SequenceEqual(next)) return false;
        }
        if (remaining.Any(site => !maps[site.Document].Retired(site.Path))) return false;
        reason = null;
        return true;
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
