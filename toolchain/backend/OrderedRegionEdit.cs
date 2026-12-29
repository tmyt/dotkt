namespace DotKt.Build;

// Only a separately lowered registration body may change. The supplying
// adapter owns the runtime meaning of the declared keys and sibling region.
internal static class OrderedRegionEdit
{
    internal static bool Match(EditDocument before, EditDocument after, out string? owner)
    {
        owner = null;
        if (before.OrderedRegions is not { } old || after.OrderedRegions is not { } next ||
            old.Surrounding != next.Surrounding || old.Regions.Length != next.Regions.Length)
            return false;

        foreach (var (prior, current) in old.Regions.Zip(next.Regions))
        {
            if (prior.Owner != current.Owner) return false;
            if (prior.Exact == current.Exact)
            {
                if (!SameMembers(prior.Members, current.Members)) return false;
                continue;
            }
            if (owner != null || !TryUnique(prior.Members, out var a) || !TryUnique(current.Members, out var b))
                return false;
            if (a.Any(pair => b.TryGetValue(pair.Key, out var replacement) && replacement != pair.Value))
                return false;
            // Changing only an item's key is not evidence of a surviving item
            // and is deliberately not a supported edit in this profile.
            var oldTargets = a.ToDictionary(pair => pair.Value, pair => pair.Key);
            if (b.Any(pair => oldTargets.TryGetValue(pair.Value, out var oldKey) && oldKey != pair.Key))
                return false;
            owner = current.Owner;
        }
        return true;
    }

    static bool SameMembers(EditOrderedMember[]? a, EditOrderedMember[]? b) =>
        a is null ? b is null : b is not null && a.SequenceEqual(b);

    static bool TryUnique(EditOrderedMember[]? members, out Dictionary<string, (string, string)> byKey)
    {
        byKey = new(StringComparer.Ordinal);
        if (members is null) return false;
        var declarations = new HashSet<(string, string)>();
        foreach (var member in members)
        {
            var declaration = (member.Document, member.Declaration);
            if (!byKey.TryAdd(member.Key, declaration) || !declarations.Add(declaration)) return false;
        }
        return true;
    }
}
