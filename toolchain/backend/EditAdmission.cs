namespace DotKt.Build;

// The state owner may veto a selected edit; a group position or generated
// integer must never decide which Kotlin declaration a method implements.
internal static class EditAdmission
{
    internal static bool Allows(EditImage before, EditImage after, SourceMap map,
        IReadOnlySet<string> creators, IDictionary<int, string> resets, out string? reason)
    {
        reason = null;
        if (!map.Structural && creators.Count == 0) return true;
        if (before.StructuralEdits == StructuralEditPolicy.Unsupported || before.StructuralEdits != after.StructuralEdits)
        {
            reason = "Structural edits require a compilation profile that isolates plugin-managed state.";
            return false;
        }
        if (before.StructuralEdits != StructuralEditPolicy.Grouped) return true;

        reason = $"The edit cannot preserve the existing state groups in {map.After.Path}.";
        var edits = map.Links.Where(l => l.Reason == SourceMap.Evidence.BlockMember &&
            (l.Before == null || l.After == null)).ToLookup(l => l.Owner);
        foreach (var header in map.Links.Where(l => l.Reason == SourceMap.Evidence.ContentHeader))
            if (!edits.Contains(header.After!)) return false;
        foreach (var owner in map.Links.Select(l => l.Owner).Union(creators))
        {
            if (map.Previous(owner) is not { } prior) return false;
            // A retained memoized callback can still close over the previous
            // family even when the sequence of generated groups is identical.
            bool newFamily = creators.Contains(owner) &&
                after.StateBoundaries.ContainsKey((map.After.Path, owner));
            if (!newFamily && Preserves(owner, prior)) continue;
            // A body expanded in place has an explicit edge to the method
            // that consumed it. Only that method's own boundary encloses the
            // expansion; an arbitrary lexical parent need not be on its stack.
            var document = map.After.Path;
            if (!before.BodyOwners.TryGetValue((document, prior), out var live) ||
                !after.BodyOwners.TryGetValue((document, owner), out var body) ||
                body.Document != document || map.Previous(body) != live ||
                !Boundary(before, live, out _) || !Boundary(after, body, out var method)) return false;
            string cause = newFamily ? "callback storage changed"
                : body.Path == owner ? "positional group continuity not established"
                : $"in-place body {owner} has no independent state boundary";
            string location = map.After.Bodies.SingleOrDefault(b => b.OwnerPath == body.Path)?.BoundaryLine is { } line
                ? $":{line}" : $" scope {body.Path}";
            resets[method] = $"{Path.GetFileName(document)}{location}: {cause}";
        }
        reason = null;
        return true;

        static bool Boundary(EditImage image, EditOccurrence body, out int method) =>
            image.Definitions.TryGetValue(body, out method) &&
            image.StateBoundaries.TryGetValue((body.Document, body.Path), out var load) && method == load.Method;

        bool Preserves(string owner, string prior)
        {
            if (map.Links.Any(l => l.Owner == owner && !l.Terminal)) return false;
            if (map.Before.Bodies.FirstOrDefault(b => b.OwnerPath == prior)?.GeneratedIntArguments is not { } x ||
                map.After.Bodies.FirstOrDefault(b => b.OwnerPath == owner)?.GeneratedIntArguments is not { } y) return false;
            bool formal = map.Links.Any(l => l.Owner == owner && l.Reason == SourceMap.Evidence.FormalArgument);
            bool grows = edits[owner].Any(l => l.Before == null) || formal && x.Length < y.Length;
            bool shrinks = edits[owner].Any(l => l.After == null) || formal && y.Length < x.Length;
            if (!grows && !shrinks) return x.AsSpan().SequenceEqual(y);
            // A replaced suffix can itself contribute arguments on either
            // side of the change. The conserved part must still be intact:
            // no substitutions, reordering or multiple gaps in this vector.
            bool replacesSuffix = formal || map.Links.Any(l => l.Owner == owner && l.Reason == SourceMap.Evidence.WrittenOperand);
            ReadOnlySpan<int> smaller = grows ? x : y, larger = grows ? y : x;
            if (larger.Length < smaller.Length) return false;
            int common = larger.CommonPrefixLength(smaller);
            return common == smaller.Length || replacesSuffix && larger.EndsWith(smaller[common..]);
        }
    }
}
