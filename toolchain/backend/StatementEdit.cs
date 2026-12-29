namespace DotKt.Build;

// Only a unique run of complete statements at the end of an existing
// block. Nothing outside it may shift to a different declaration path.
internal sealed record StatementEdit(string Document, string Owner, string[] Roots, bool Insertion)
{
    internal bool Contains(string document, string path) => document == Document &&
        Roots.Any(root => root == path || path.StartsWith(root + "/", StringComparison.Ordinal));

    internal static StatementEdit? Match(EditDocument before, EditDocument after)
    {
        bool insertion = before.Chunks.Length < after.Chunks.Length;
        var longer = insertion ? after : before;
        var shorter = insertion ? before : after;
        int delta = longer.Chunks.Length - shorter.Chunks.Length;
        if (delta == 0) return null;
        int common = 0;
        while (common < shorter.Chunks.Length && longer.Chunks[common] == shorter.Chunks[common]) common++;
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
                // The syntax hash masks literals. Before declaring two sibling
                // runs ambiguous, check all retained tokens, including literals.
                var edit = new StatementEdit(longer.Path, first.OwnerPath, inserted.Select(s => s.Path).ToArray(), insertion);
                if (!shorter.Literals.Select(l => (l.Kind, l.Value)).SequenceEqual(
                    longer.Literals.Where(l => !edit.Contains(longer.Path, l.Path)).Select(l => (l.Kind, l.Value)))) continue;
                // An identical sibling on either side makes the insertion
                // ambiguous, even when only the last position is supported.
                if (selected != null || inserted[^1] != statements[^1]) return null;
                selected = edit;
            }
        }
        if (selected == null || shorter.Statements.Any(s => selected.Contains(shorter.Path, s.Path))) return null;
        var retained = longer.Literals.Where(l => !selected.Contains(longer.Path, l.Path));
        if (!shorter.Literals.SequenceEqual(retained)) return null;
        return selected;
    }
}
