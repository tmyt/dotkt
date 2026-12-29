namespace DotKt.Build;

// The state owner may veto a selected edit; a group position or generated
// integer must never decide which Kotlin declaration a method implements.
internal static class EditAdmission
{
    internal static bool AllowsRecreation(EditImage before, EditImage after,
        IReadOnlyDictionary<string, SourceMap> maps, EditOccurrence creator,
        IDictionary<int, string> resets, out string? reason)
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
            if (map.Links.Any(l => l.Owner == site.Path)) continue; // Planned by Allows, including a possible reset.
            if (map.Before.Bodies.FirstOrDefault(b => b.OwnerPath == prior)?.GeneratedIntArguments is not { } old ||
                map.After.Bodies.FirstOrDefault(b => b.OwnerPath == site.Path)?.GeneratedIntArguments is not { } next ||
                !old.AsSpan().SequenceEqual(next))
            {
                // An expanded region can change group arguments even when its
                // own syntax did not change. It shares its creator's epoch.
                if (Scope(before, after, map, site.Path, prior) is not { } scope) return false;
                Reset(map.After, scope.Body, scope.Candidate, resets, "expanded group continuity not established");
            }
        }
        if (remaining.Any(site => !maps[site.Document].Retired(site.Path))) return false;
        reason = null;
        return true;
    }

    // Replacing a closure in a helper does not change the delegate already
    // held by remember. Follow selected callers up to the first enclosing
    // group(s), even in unchanged documents. A newly appended cache has
    // no predecessor that could be retained.
    internal static ILookup<string, string> MemoizedOwners(EditImage image, IEnumerable<RecreatedCallback> callbacks)
    {
        IEnumerable<(string Document, string Path)> Callers()
        {
            if (image.StructuralEdits != StructuralEditPolicy.Grouped) yield break;
            var pending = new Stack<int>(callbacks.Where(c => c.PreviousPath != null)
                .Select(c => image.Definitions[c.LiveCreator]));
            if (pending.Count == 0) yield break;
            var incoming = image.DefinitionUses.ToLookup(edge => edge.Definition, edge => edge.Body);
            var groups = image.Documents.SelectMany(d => d.Bodies.Where(b => b.ManagedState)
                .Select(b => (d.Path, b.OwnerPath))).ToHashSet();
            var definitions = image.Definitions.ToDictionary(p => p.Value, p => p.Key);
            var seen = new HashSet<int>();
            while (pending.TryPop(out int token))
            {
                if (!seen.Add(token)) continue;
                if (definitions.TryGetValue(token, out var body) && groups.Contains((body.Document, body.Path)))
                    yield return (body.Document, body.Path);
                else foreach (var caller in incoming[token]) pending.Push(caller);
            }
        }
        return Callers().ToLookup(key => key.Document, key => key.Path);
    }

    internal static (EditOccurrence Body, int Live, int Candidate)? Scope(
        EditImage before, EditImage after, SourceMap map, string owner, string prior)
    {
        if (before.StructuralEdits != StructuralEditPolicy.Grouped || before.StructuralEdits != after.StructuralEdits)
            return null;
        var document = map.After.Path;
        if (!before.BodyOwners.TryGetValue((document, prior), out var live) ||
            !after.BodyOwners.TryGetValue((document, owner), out var body) ||
            body.Document != document || map.Previous(body) != live ||
            !Boundary(before, live, out var oldMethod) || !Boundary(after, body, out var method)) return null;
        return (body, oldMethod, method);

        static bool Boundary(EditImage image, EditOccurrence body, out int method) =>
            image.Definitions.TryGetValue(body, out method) &&
            image.StateBoundaries.TryGetValue((body.Document, body.Path), out var load) && method == load.Method;
    }

    static void Reset(EditDocument document, EditOccurrence body, int method,
        IDictionary<int, string> resets, string cause)
    {
        string location = document.Bodies.SingleOrDefault(b => b.OwnerPath == body.Path)?.BoundaryLine is { } line
            ? $":{line}" : $" scope {body.Path}";
        resets[method] = $"{Path.GetFileName(document.Path)}{location}: {cause}";
    }

    internal static bool Allows(EditImage before, EditImage after, SourceMap map,
        IReadOnlySet<string> creators, IDictionary<int, string> resets,
        ISet<int> retired, IReadOnlySet<int> priorTails, out string? reason)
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
            if (!edits.Contains(header.After!) && !map.Links.Any(l =>
                l.Owner == header.After && l.Reason == SourceMap.Evidence.ReplacedBlock)) return false;
        foreach (var owner in map.Links.Select(l => l.Owner).Union(creators))
        {
            if (map.Previous(owner) is not { } prior) return false;
            // A retained memoized callback can still close over the previous
            // family even when the sequence of generated groups is identical.
            bool newFamily = creators.Contains(owner);
            bool grows = false, shrinks = false;
            bool stable = !newFamily && Preserves(owner, prior, out grows, out shrinks);
            if (stable && !grows && !shrinks) continue;
            // A body expanded in place has an explicit edge to the method
            // that consumed it. Only that method's own boundary encloses the
            // expansion; an arbitrary lexical parent need not be on its stack.
            if (Scope(before, after, map, owner, prior) is not { } scope)
            {
                // A helper without any enclosing adapter group has no
                // positional state of its own to track.
                if (stable) continue;
                return false;
            }
            var (body, oldMethod, method) = scope;
            // Applying a delta acknowledges the code, not a frame. If a
            // suffix was removed since the last epoch change it may still
            // occupy the live slot table when new content is appended.
            if (stable && !(grows && (shrinks || priorTails.Contains(oldMethod))))
            {
                if (shrinks) retired.Add(method);
                continue;
            }
            string cause = newFamily ? "callback storage changed"
                : stable ? "a removed group may still occupy this position"
                : body.Path == owner ? "positional group continuity not established"
                : $"in-place body {owner} has no independent state boundary";
            Reset(map.After, body, method, resets, cause);
        }
        reason = null;
        return true;

        bool Preserves(string owner, string prior, out bool grows, out bool shrinks)
        {
            grows = shrinks = false;
            if (map.Links.Any(l => l.Owner == owner && !l.Terminal)) return false;
            if (map.Before.Bodies.FirstOrDefault(b => b.OwnerPath == prior)?.GeneratedIntArguments is not { } x ||
                map.After.Bodies.FirstOrDefault(b => b.OwnerPath == owner)?.GeneratedIntArguments is not { } y) return false;
            bool formal = map.Links.Any(l => l.Owner == owner && l.Reason == SourceMap.Evidence.FormalArgument);
            grows = edits[owner].Any(l => l.Before == null) || formal && x.Length < y.Length;
            shrinks = edits[owner].Any(l => l.After == null) || formal && y.Length < x.Length;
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
