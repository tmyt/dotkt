namespace DotKt.Build;

// A coordinate has meaning only within its source tree. The root is paired by
// document, fixed children by their slot in a verified enclosing syntax, and
// block children by a unique ordered embedding. New/retired subtrees have no
// corresponding coordinate, even if a different node now occupies that slot.
internal sealed class SourceMap(EditDocument previous, EditDocument candidate)
{
    internal enum Evidence { BlockMember, FormalArgument, WrittenOperand, ContentHeader, ReplacedBlock, ReturnEnvelope }
    internal sealed record Link(string? Before, string? After, string Owner, Evidence Reason, bool Terminal = true);
    internal readonly List<Link> Links = [];
    internal EditDocument Before => previous;
    internal EditDocument After => candidate;
    internal bool Structural => Links.Count != 0;

    readonly Dictionary<string, string?> prior = new(StringComparer.Ordinal);
    readonly HashSet<string> retired = new(StringComparer.Ordinal);
    readonly Dictionary<string, string> pairedStatements = new(StringComparer.Ordinal);

    // Previous(path) also resolves inherited positional paths. Only an
    // explicitly checked member pair can justify a debugger breakpoint
    // after replacement of the body at that position.
    internal bool TryGetRetainedStatement(string path, out string previousPath) =>
        pairedStatements.TryGetValue(path, out previousPath!);

    internal string? Previous(string path)
    {
        for (string prefix = path; ; )
        {
            if (prior.TryGetValue(prefix, out string? old)) return old == null ? null : old + path[prefix.Length..];
            int slash = prefix.LastIndexOf('/');
            if (slash < 0) return path;
            prefix = prefix[..slash];
        }
    }

    internal bool SameCaptures(IReadOnlyList<string> before, IReadOnlyList<string> after) =>
        before.Count == after.Count && before.Zip(after).All(p => p.First == Previous(p.Second));

    internal bool Retired(string path)
    {
        while (!retired.Contains(path))
        {
            int slash = path.LastIndexOf('/');
            if (slash < 0) return false;
            path = path[..slash];
        }
        return true;
    }

    internal EditOccurrence? Previous(EditOccurrence value)
    {
        if (Previous(value.Path) is not { } path) return null;
        if (value.Kind != BirDefinitionOriginKind.ClosureField || value.GeneratedRole == null)
            return value with { Path = path };
        return Previous(value.GeneratedRole) is { } capture ? value with { Path = path, GeneratedRole = capture } : null;
    }

    sealed record Region(string Path, int Begin, int End, EditBlock? Block = null,
        EditStatement? Member = null, EditValueOperand? Argument = null, EditBodySyntax? Body = null)
    {
        public List<Region> Children { get; } = [];
    }

    static Region Tree(EditDocument doc)
    {
        var root = new Region("0", 0, doc.Chunks.Length);
        var levels = new Stack<Region>();
        levels.Push(root);
        var regions = doc.Bodies.Where(b => b.Syntax != null)
            .Select(b => new Region(b.OwnerPath, b.Syntax!.Begin, b.Syntax.End, Body: b.Syntax))
            .Concat(doc.Blocks.Select(b => new Region(b.Path, b.Begin, b.End, Block: b)))
            .Concat(doc.Statements.Select(s => new Region(s.Path, s.Begin, s.End, Member: s)))
            .Concat(doc.Operands.Select(o => new Region(o.Path, o.Begin, o.End, Argument: o)));
        foreach (var child in regions.OrderBy(r => r.Begin).ThenByDescending(r => r.End).ThenBy(r => r.Path.Length))
        {
            while (!child.Path.StartsWith(levels.Peek().Path + "/", StringComparison.Ordinal)) levels.Pop();
            levels.Peek().Children.Add(child);
            levels.Push(child);
        }
        return root;
    }

    internal bool Align(EditImage oldImage, EditImage newImage)
    {
        if ((previous.SyntaxSha256 == candidate.SyntaxSha256 ||
             previous.SurfaceSha256 == candidate.SurfaceSha256 &&
             previous.Bodies.Select(b => b.OwnerPath).SequenceEqual(candidate.Bodies.Select(b => b.OwnerPath))) &&
            StableEdges(previous).SequenceEqual(StableEdges(candidate))) return true;

        // The masked syntax can stay identical when two overloaded calls
        // trade places. A lexical slot is stable only under the same selected
        // parent and formal; independent leaf bodies may change their calls.
        static IEnumerable<(string Path, string? Target, string? Input)> StableEdges(EditDocument doc)
        {
            var owners = new HashSet<string>(StringComparer.Ordinal);
            foreach (var body in doc.Bodies)
                for (string p = body.OwnerPath; p.Contains('/'); p = Parent(p))
                    owners.Add(Parent(p));
            foreach (var member in doc.Statements)
                if (owners.Contains(member.Path)) yield return (member.Path, member.Call, member.Initializer);
            foreach (var slot in doc.Operands)
                if (slot.LambdaPath != null || slot.CallPath != null && owners.Contains(slot.CallPath))
                    yield return (slot.Path, slot.Contract, slot.Read);
        }

        return Pair(Tree(previous), Tree(candidate));

        static bool Proven(EditImage image, EditDocument doc, EditValueOperand slot) =>
            slot.LambdaPath == null ? slot.Read != null : slot.DirectLambda &&
                image.BodyOwners.ContainsKey((doc.Path, slot.LambdaPath));

        bool Pair(Region a, Region b)
        {
            if (a.Block is { } block)
            {
                if (b.Block is not { } next || Previous(next.OwnerPath) != block.OwnerPath) return false;
                int checkpoint = Links.Count;
                if (Sequence(a, b)) return true;
                if (EditAdmission.Scope(oldImage, newImage, this, next.OwnerPath, block.OwnerPath) == null)
                    return false;
                // The body is known, but its occupants have no unique history.
                // Drop every tentative match in it. Never let a partial match
                // authorize reusing a child of a replaced block.
                Links.RemoveRange(checkpoint, Links.Count - checkpoint);
                foreach (string path in prior.Keys.Where(p => p.StartsWith(b.Path + "/", StringComparison.Ordinal)).ToArray())
                    prior.Remove(path);
                retired.RemoveWhere(p => p.StartsWith(a.Path + "/", StringComparison.Ordinal));
                foreach (string path in pairedStatements.Keys.Where(p => p.StartsWith(b.Path + "/", StringComparison.Ordinal)).ToArray())
                    pairedStatements.Remove(path);
                Unpair(a, b, next.OwnerPath, Evidence.ReplacedBlock, false);
                return true;
            }
            if (b.Block != null) return false;
            if (a.Body?.Value is { } from && b.Body?.Value is { } to && from.Explicit != to.Explicit)
            {
                // The enclosing declaration and its header have already been paired.
                // Rebase the returned expression, not any syntax of the wrapper.
                if (Previous(b.Path) != a.Path) return false;
                int checkpoint = Links.Count;
                prior.Add(to.Path, from.Path);
                if (!Independent(a, b) &&
                    (!PairContents(Returned(a, from), Returned(b, to)) || Links.Count != checkpoint)) return false;
                Links.Add(new(from.Path, to.Path, b.Path, Evidence.ReturnEnvelope));
                return true;
            }
            if (a.Argument is { } x && b.Argument is { } y)
            {
                if (!SameTarget(x.Contract, y.Contract)) return false;
                if (x.LambdaPath == null && y.LambdaPath == null && (x.Read != null || y.Read != null) && !SameRead(x, y)) return false;
                if ((x.LambdaPath == null) != (y.LambdaPath == null))
                {
                    if (x.Contract == null || !Proven(oldImage, previous, x) || !Proven(newImage, candidate, y)) return false;
                    bool terminal = Terminal(previous, x) && Terminal(candidate, y);
                    Unpair(a, b, y.OwnerPath, Evidence.FormalArgument, terminal);
                    return true;
                }
            }
            else if (a.Argument != b.Argument) return false;
            return PairContents(a, b);
        }

        static Region Returned(Region body, EditReturnedValue value)
        {
            var result = new Region(value.Path, value.Begin, value.End);
            Add(body.Children);
            return result;

            void Add(List<Region> children)
            {
                foreach (var child in children)
                    if (child.Path.StartsWith(value.Path + "/", StringComparison.Ordinal))
                        result.Children.Add(child);
                    else if (value.Path.StartsWith(child.Path + "/", StringComparison.Ordinal))
                        Add(child.Children);
            }
        }

        bool PairContents(Region a, Region b)
        {
            if (a.Children.Count != b.Children.Count) return false;
            int left = a.Begin, right = b.Begin;
            foreach (var (first, second) in a.Children.Zip(b.Children))
            {
                if (first.Path[a.Path.Length..] != second.Path[b.Path.Length..] ||
                    !Fixed(left, first.Begin, right, second.Begin) || !Pair(first, second)) return false;
                left = first.End;
                right = second.End;
            }
            if (!Fixed(left, a.End, right, b.End)) return false;
            if (a.Member != null && b.Member != null) pairedStatements.Add(b.Path, a.Path);
            return true;
        }

        bool Fixed(int left, int end, int right, int stop)
        {
            if (end - left != stop - right) return false;
            while (left < end)
            {
                var x = previous.Chunks[left++];
                var y = candidate.Chunks[right++];
                if (x.Syntax == y.Syntax) continue;
                if (x.Leaf is { Direct: true } old && y.Leaf is { Direct: true } leaf &&
                    Previous(leaf.OwnerPath) == old.OwnerPath) continue;
                if (x.Header is not { } from || y.Header is not { } to || from.Shape != to.Shape ||
                    Previous(to.OwnerPath) != from.OwnerPath || Previous(to.ContentPath) != from.ContentPath) return false;
                Links.Add(new(from.ContentPath, to.ContentPath, to.OwnerPath, Evidence.ContentHeader));
            }
            return true;
        }

        bool Independent(Region a, Region b) =>
            previous.Bodies.Any(body => body.OwnerPath == (a.Block?.OwnerPath ?? a.Path) && body.Independent) &&
            candidate.Bodies.Any(body => body.OwnerPath == (b.Block?.OwnerPath ?? b.Path) && body.Independent);

        // The source key is a document-qualified occurrence, optionally
        // followed by the selected formal ordinal. Only this document's
        // coordinates can be relocated by this map.
        bool SameTarget(string? old, string? next)
        {
            if (next == null || old == null) return old == next;
            var prefix = $"source:{candidate.Path.Length}:{candidate.Path}:";
            if (!next.StartsWith(prefix, StringComparison.Ordinal)) return old == next;
            int end = next.IndexOf(':', prefix.Length);
            if (end < 0) end = next.Length;
            return Previous(next[prefix.Length..end]) is { } path &&
                old == prefix + path + next[end..];
        }

        bool Sequence(Region a, Region b)
        {
            var xs = a.Children;
            var ys = b.Children;
            if (xs.Any(r => r.Member == null) || ys.Any(r => r.Member == null)) return false;
            string owner = b.Block!.OwnerPath;
            if (Independent(a, b)) return true;
            if (xs.Count != ys.Count &&
                oldImage.Environments.TryGetValue((previous.Path, a.Block!.OwnerPath), out var oldFrame) &&
                newImage.Environments.TryGetValue((candidate.Path, owner), out var newFrame) &&
                !SameCaptures(oldFrame, newFrame))
            {
                // The creator itself needs a new incarnation. Do not retarget
                // descendants of the old instance based on their field shapes.
                if (newImage.StructuralEdits == StructuralEditPolicy.Grouped) return false;
                Unpair(a, b, owner, Evidence.BlockMember, false);
                return true;
            }
            bool grow = xs.Count <= ys.Count;
            var shorter = grow ? xs : ys;
            var longer = grow ? ys : xs;
            // Compute both extremal embeddings. If they differ there are at
            // least two legal histories. Never choose one by source order.
            int[] indices = new int[shorter.Count];
            bool Fits(int i, int j) => shorter.Count == longer.Count ||
                (grow ? Compatible(xs[i], ys[j]) : Compatible(xs[j], ys[i]));
            for (int i = 0, j = 0; i < shorter.Count; i++)
            {
                while (j < longer.Count && !Fits(i, j)) j++;
                if (j == longer.Count) return false;
                indices[i] = j++;
            }
            var latest = new int[indices.Length];
            var fixedSlots = new Dictionary<string, string>();
            var possible = new bool[longer.Count];
            for (int i = shorter.Count - 1, j = longer.Count - 1; i >= 0; i--, j--)
            {
                while (j > indices[i] && !Fits(i, j)) j--;
                latest[i] = j;
                possible.AsSpan(indices[i], j - indices[i] + 1).Fill(true);
                if (j == indices[i]) fixedSlots[ys[grow ? j : i].Path] = xs[grow ? i : j].Path;
            }
            if (!indices.AsSpan().SequenceEqual(latest))
            {
                var image = grow ? newImage : oldImage;
                var doc = grow ? candidate : previous;
                var fresh = longer.Where((r, j) => !possible[j] || !shorter.Any(s =>
                    grow ? Compatible(s, r) : Compatible(r, s))).Select(r => r.Path).ToHashSet();
                for (int i = 0; i < indices.Length; i++)
                {
                    if (indices[i] == latest[i]) continue;
                    int selected = -1;
                    for (int j = indices[i]; j <= latest[i]; j++)
                    {
                        if (!Fits(i, j)) continue;
                        var from = xs[grow ? i : j];
                        var to = ys[grow ? j : i];
                        if (from.Children.Zip(to.Children).Any(p =>
                            p.First.Argument?.Read is { } x && p.Second.Argument?.Read is { } y &&
                            (fixedSlots.TryGetValue(y, out var mapped) ? mapped != x :
                                !x.StartsWith(a.Path + "/") && !y.StartsWith(b.Path + "/") && Previous(y) != x))) continue;
                        // A new lexical binding and its users form a fresh
                        // region. Never rank candidates by capture layout:
                        // adding another existing variable is a legal edit.
                        if (longer[j].Children.Any(c => c.Argument?.LambdaPath is { } lambda &&
                            image.Environments.TryGetValue((doc.Path, lambda), out var bindings) &&
                            bindings.Any(fresh.Contains))) continue;
                        if (selected != -1) return false;
                        selected = j;
                    }
                    if (selected == -1 || i > 0 && selected <= indices[i - 1]) return false;
                    indices[i] = selected;
                }
            }
            var pending = new List<int>();
            int retained = 0;
            for (int j = 0; j < longer.Count; j++)
            {
                if (retained == indices.Length || indices[retained] != j)
                {
                    pending.Add(Links.Count);
                    Unpair(grow ? null : longer[j], grow ? longer[j] : null,
                        owner, Evidence.BlockMember, true);
                    continue;
                }
                var old = xs[grow ? retained : j];
                var next = ys[grow ? j : retained];
                retained++;
                // An independent leaf owns its calls. Replacing its whole
                // body need not retain the previous call (or even a call).
                if (previous.Chunks[old.Begin].Leaf is { Direct: true } &&
                    candidate.Chunks[next.Begin].Leaf is { Direct: true }) continue;
                if (!SameTarget(old.Member!.Call, next.Member!.Call) ||
                    !SameTarget(old.Member.Initializer, next.Member.Initializer)) return false;
                if (next.Member.Call != null && xs.Count != ys.Count &&
                    !SameInputs(old, next))
                {
                    pending.Add(Links.Count);
                    Unpair(old, next, owner, Evidence.WrittenOperand, true);
                    continue;
                }
                // Only a surviving member can keep a positional slot beyond
                // this boundary. Retiring the rest leaves a complete suffix.
                foreach (int index in pending) Links[index] = Links[index] with { Terminal = false };
                pending.Clear();
                prior.Add(next.Path, old.Path);
                if (xs.Count != ys.Count) Links.Add(new(old.Path, next.Path, owner, Evidence.BlockMember));
                if (!Pair(old, next)) return false;
            }
            return true;
        }

        // A selected callee is the same denotation, not necessarily the same
        // call site. A changed statement is still checked in full by Pair.
        bool Compatible(Region a, Region b)
        {
            var x = a.Member!;
            var y = b.Member!;
            if (!SameTarget(x.Call, y.Call) || !SameTarget(x.Initializer, y.Initializer)) return false;
            if (x.Call == null && previous.Chunks[x.Begin].Syntax != candidate.Chunks[y.Begin].Syntax) return false;
            foreach (var (child, peer) in a.Children.Zip(b.Children))
            {
                if (child.Argument is { LambdaPath: not null } left &&
                    peer.Argument is { LambdaPath: not null } right && !SameTarget(left.Contract, right.Contract)) return false;
            }
            return true;
        }

        // A compiler-selected local follows its declaration even when a
        // preceding statement changes both the read and its target's paths.
        bool SameRead(EditValueOperand x, EditValueOperand y) =>
            x.Read != null && y.Read != null && Previous(y.Read) == x.Read;

        bool SameInputs(Region a, Region b)
        {
            foreach (var (left, right) in a.Children.Zip(b.Children))
                if (left.Argument is { LambdaPath: null } x && right.Argument is { LambdaPath: null } y &&
                    (x.Read != null || y.Read != null) && !SameRead(x, y)) return false;
            return true;
        }
    }

    void Unpair(Region? old, Region? next, string owner, Evidence reason, bool terminal)
    {
        if (old != null) retired.Add(old.Path);
        if (next != null) prior.Add(next.Path, null);
        Links.Add(new(old?.Path, next?.Path, owner, reason, terminal));
    }

    static string Parent(string path) => path[..path.LastIndexOf('/')];

    static bool Terminal(EditDocument document, EditValueOperand argument) =>
        argument.CallPath is { } call && document.Statements.LastOrDefault(s => s.OwnerPath == argument.OwnerPath)
            is { Call: not null } last && last.Path == call;
}
