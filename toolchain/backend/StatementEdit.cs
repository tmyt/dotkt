namespace DotKt.Build;

// Only a unique run of complete tail statements or one direct value argument.
// Nothing outside the selected roots may shift to a different declaration path.
internal sealed record StatementEdit(string Document, string Owner, string[] Roots, bool Insertion, string[] Callers,
    string? ArgumentLambda = null)
{
    internal bool Contains(string document, string path) => document == Document &&
        Roots.Any(root => root == path || path.StartsWith(root + "/", StringComparison.Ordinal));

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
        while (common < shorter.Chunks.Length)
        {
            var a = shorter.Chunks[common];
            var b = longer.Chunks[common];
            if (a.Exact != b.Exact)
            {
                if (a.Header == null || a.Header != b.Header) break;
                arguments.Add((common, a.Header));
            }
            common++;
        }
        int end = shorter.Chunks.Length;
        while (end > 0 && longer.Chunks[end - 1 + delta] == shorter.Chunks[end - 1]) end--;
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
                var edit = new StatementEdit(longer.Path, first.OwnerPath, inserted.Select(s => s.Path).ToArray(), insertion,
                    headers.Select(h => h.OwnerPath).Distinct().ToArray());
                // An identical sibling on either side makes the insertion
                // ambiguous, even when only the last position is supported.
                if (selected != null || inserted[^1] != statements[^1]) return null;
                selected = edit;
            }
        }
        if (selected == null || shorter.Statements.Any(s => selected.Contains(shorter.Path, s.Path))) return null;
        // The chunk proofs already include all unmasked values. The enclosing
        // implementation is replaced as a unit, including its new operands.
        bool Keep(EditLiteral l) => !selected.Callers.Contains(l.OwnerPath);
        var retained = longer.Literals.Where(l => Keep(l) && !selected.Contains(longer.Path, l.Path));
        if (!shorter.Literals.Where(Keep).SequenceEqual(retained)) return null;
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
