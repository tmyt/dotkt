namespace DotKt.Build;

// Only a unique run of complete tail statements or one direct value argument.
// Nothing outside the selected roots may shift to a different declaration path.
internal sealed record StatementEdit(string Document, string Owner, string[] Roots, bool Insertion, string[] Callers,
    string? ArgumentLambda = null)
{
    internal sealed record RetainedBody(string Owner, bool Replace);
    internal RetainedBody[] Retained { get; init; } = [];

    static bool CompatibleLeaf(EditLeaf? a, EditLeaf? b) =>
        a != null && b != null && a.Direct == b.Direct && (a.Direct || a.Shape == b.Shape);

    // An alternative is a veto, never proof of identity. Ignore occurrence paths
    // here: a prepended statement would shift them. Compare whole siblings, not
    // just the suffix displaced by the total number of inserted chunks.
    static bool Competes(EditDocument shorter, EditStatement prior, EditDocument longer, EditStatement added)
    {
        int length = prior.End - prior.Begin;
        if (added.End - added.Begin != length) return false;
        for (int i = 0; i < length; i++)
        {
            var a = shorter.Chunks[prior.Begin + i];
            var b = longer.Chunks[added.Begin + i];
            if (a.Exact != b.Exact && !CompatibleLeaf(a.Leaf, b.Leaf)) return false;
        }
        return true;
    }

    internal bool Contains(string document, string path) => document == Document &&
        Roots.Any(root => root == path || path.StartsWith(root + "/", StringComparison.Ordinal));

    // A grouped plugin may key state with an argument derived from the span of
    // an unchanged branch. Replacing the enclosing method would otherwise
    // bypass the instruction comparison for that key. Only the tail's owner
    // can gain arguments, and only after those of the retained code. This is
    // a veto on an independently matched edit, never a way to pair bodies.
    internal bool PreservesGroupArguments(EditDocument before, EditDocument after)
    {
        var shorter = Insertion ? before : after;
        var longer = Insertion ? after : before;
        foreach (var owner in Callers.Append(Owner))
        {
            if (shorter.Bodies.FirstOrDefault(b => b.OwnerPath == owner)?.GeneratedIntArguments is not { } old ||
                longer.Bodies.FirstOrDefault(b => b.OwnerPath == owner)?.GeneratedIntArguments is not { } current ||
                !current.AsSpan().StartsWith(old) || owner != Owner && current.Length != old.Length)
                return false;
        }
        return true;
    }

    internal static StatementEdit[]? Match(EditDocument before, EditDocument after, StructuralEditPolicy policy)
    {
        if ((MatchOperand(before, after, policy) ?? MatchAppend(before, after)) is { } single) return [single];
        return MatchLocal(before, after, true) ?? MatchLocal(after, before, false);
    }

    static StatementEdit? MatchAppend(EditDocument before, EditDocument after)
    {
        bool insertion = before.Chunks.Length < after.Chunks.Length;
        var longer = insertion ? after : before;
        var shorter = insertion ? before : after;
        int delta = longer.Chunks.Length - shorter.Chunks.Length;
        if (delta == 0) return null;
        int common = 0;
        var arguments = new List<(int Index, EditCallHeader Header)>();
        var leaves = new List<(int Index, RetainedBody Body)>();
        while (common < shorter.Chunks.Length)
        {
            var a = shorter.Chunks[common];
            var b = longer.Chunks[common];
            if (a.Exact != b.Exact)
            {
                if (a.Header != null && a.Header == b.Header)
                    arguments.Add((common, a.Header));
                else if (a.Leaf is { } x && b.Leaf is { } y &&
                         x.OwnerPath == y.OwnerPath && CompatibleLeaf(x, y))
                    leaves.Add((common, new(x.OwnerPath, x.Shape != y.Shape)));
                else break;
            }
            common++;
        }
        int end = shorter.Chunks.Length;
        while (end > 0 && longer.Chunks[end - 1 + delta].Exact == shorter.Chunks[end - 1].Exact) end--;
        if (end > common) return null;

        StatementEdit? selected = null;
        foreach (var block in longer.Statements.GroupBy(s => s.Path[..s.Path.LastIndexOf('/')]))
        {
            var statements = block.OrderBy(s => s.Begin).ToArray();
            foreach (var first in statements.Where(s => s.Begin >= end && s.Begin <= common))
            {
                var inserted = statements.Where(s => s.Begin >= first.Begin && s.End <= first.Begin + delta).ToArray();
                if (inserted.Length == 0 || inserted[^1].End != first.Begin + delta) continue;
                // The producer identifies the direct trailing lambda. A surrounding
                // statement (e.g. the condition of an if) isn't such a link.
                var headers = arguments.Where(arg => arg.Index < first.Begin).Select(arg => arg.Header).ToArray();
                if (headers.Any(h => h.ContentPath != first.OwnerPath)) continue;
                // An identical sibling on either side makes the insertion
                // ambiguous, even when only the last position is supported.
                if (selected != null || inserted[^1] != statements[^1]) return null;
                var retained = leaves.Where(l => l.Index < first.Begin).Select(l => l.Body).ToArray();
                foreach (var leaf in retained)
                {
                    var prior = statements.FirstOrDefault(s => s.End <= first.Begin &&
                        leaf.Owner.StartsWith(s.Path + "/", StringComparison.Ordinal));
                    if (prior == null || inserted.Any(s => Competes(shorter, prior, longer, s))) return null;
                }
                selected = new(longer.Path, first.OwnerPath, inserted.Select(s => s.Path).ToArray(), insertion,
                    headers.Select(h => h.OwnerPath).Distinct().ToArray()) { Retained = retained };
            }
        }
        if (selected == null || shorter.Statements.Any(s => selected.Contains(shorter.Path, s.Path))) return null;
        // Header operands belong to the replacement. Independent leaf changes
        // still need the ordinary body or literal proof for their own implementation.
        bool Keep(EditLiteral l) => !selected.Callers.Contains(l.OwnerPath) &&
            !selected.Retained.Any(body => body.Owner == l.OwnerPath);
        var unchanged = longer.Literals.Where(l => Keep(l) && !selected.Contains(longer.Path, l.Path));
        if (!shorter.Literals.Where(Keep).SequenceEqual(unchanged)) return null;
        return selected;
    }

    // One final callback-bearing call can acquire a fresh local in front of
    // it. Retire both affected regions as a unit on undo: the old handler
    // must never occupy the new local's structural path.
    static StatementEdit[]? MatchLocal(EditDocument bare, EditDocument withLocal, bool adding)
    {
        if (bare.ValueOperands is not { } old || withLocal.ValueOperands is not { } next) return null;
        var previous = bare.Statements.ToDictionary(s => s.Path);
        StatementEdit[]? selected = null;
        foreach (var block in withLocal.Statements.GroupBy(s => s.Path[..s.Path.LastIndexOf('/')]))
        {
            var tail = block.OrderBy(s => s.Begin).TakeLast(2).ToArray();
            if (tail is not [var local, var call] || local.Initializer == null || call.Call == null ||
                local.Initializer == call.Call || local.End != call.Begin || previous.ContainsKey(call.Path) ||
                !previous.TryGetValue(local.Path, out var original) || original.Call != call.Call ||
                original.OwnerPath != call.OwnerPath || original.Begin != local.Begin) continue;
            if (!bare.Chunks.AsSpan(..original.Begin).SequenceEqual(withLocal.Chunks.AsSpan(..local.Begin)) ||
                !bare.Chunks.AsSpan(original.End..).SequenceEqual(withLocal.Chunks.AsSpan(call.End..))) continue;
            var previousHandlers = old.Operands.Where(a => a.CallPath == original.Path && a.Contract != null).ToArray();
            var handlers = next.Operands.Where(a => a.CallPath == call.Path && a.Contract != null).ToArray();
            if (previousHandlers is not [{ DirectLambda: true, LambdaPath: { } before }] ||
                handlers is not [{ DirectLambda: true, LambdaPath: { } after }] ||
                previousHandlers[0].Contract != handlers[0].Contract ||
                previousHandlers[0].Exact == handlers[0].Exact) continue;
            if (selected != null) return null;
            selected = [
                new(bare.Path, original.OwnerPath, [original.Path], !adding, [], before),
                new(withLocal.Path, call.OwnerPath, [local.Path, call.Path], adding, [], after)
            ];
        }
        return selected;
    }

    static bool Terminal(EditDocument document, EditValueOperand operand)
    {
        if (operand.CallPath is not { } call) return false;
        var last = document.Statements.LastOrDefault(s => s.OwnerPath == operand.OwnerPath);
        return last?.Call != null && last.Path == call;
    }

    static StatementEdit? MatchOperand(EditDocument before, EditDocument after, StructuralEditPolicy policy)
    {
        if (before.ValueOperands is not { } old || after.ValueOperands is not { } next ||
            old.Surrounding != next.Surrounding || old.Operands.Length != next.Operands.Length) return null;

        StatementEdit? selected = null;
        foreach (var (a, b) in old.Operands.Zip(next.Operands))
        {
            if (a == b) continue;
            if (selected != null || a.Path != b.Path || a.OwnerPath != b.OwnerPath || a.Exact == b.Exact ||
                a.Contract == null || a.Contract != b.Contract) return null;
            // A grouped cache still occupies a position. An insertion
            // before a later sibling can make it take the wrong group.
            if (policy == StructuralEditPolicy.Grouped && (!Terminal(before, a) || !Terminal(after, b))) return null;
            bool insertion = a.LambdaPath == null;
            var (read, lambda) = insertion ? (a, b) : (b, a);
            if (read.LambdaPath != null || !lambda.DirectLambda || lambda.LambdaPath is not { } implementation) return null;
            selected = new(after.Path, lambda.OwnerPath, [lambda.Path], insertion, [], implementation);
        }
        return selected;
    }
}
