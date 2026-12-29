namespace DotKt.Build;

// A coordinate has meaning only within its source tree. The root is paired by
// document, fixed children by their slot in a verified enclosing syntax, and
// block children by a unique ordered embedding. New/retired subtrees have no
// corresponding coordinate, even if a different node now occupies that slot.
internal sealed class SourceMap(EditDocument previous, EditDocument candidate)
{
    internal enum Evidence { BlockMember, FormalArgument, WrittenOperand, ContentHeader }
    internal sealed record Link(string? Before, string? After, string Owner, Evidence Reason, bool Terminal = true);
    internal readonly List<Link> Links = [];
    internal EditDocument Before => previous;
    internal EditDocument After => candidate;
    internal bool Structural => Links.Count != 0;

    readonly Dictionary<string, string?> prior = new(StringComparer.Ordinal);
    readonly HashSet<string> retired = new(StringComparer.Ordinal);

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
        EditStatement? Member = null, EditValueOperand? Argument = null)
    {
        public List<Region> Children { get; } = [];
    }

    static Region Tree(EditDocument doc)
    {
        var root = new Region("0", 0, doc.Chunks.Length);
        var levels = new Stack<Region>();
        levels.Push(root);
        var regions = doc.Blocks.Select(b => new Region(b.Path, b.Begin, b.End, Block: b))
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
        if (previous.SyntaxSha256 == candidate.SyntaxSha256 ||
            previous.SurfaceSha256 == candidate.SurfaceSha256 &&
            previous.Bodies.Select(b => b.OwnerPath).SequenceEqual(candidate.Bodies.Select(b => b.OwnerPath)))
            return true; // The producer kept every declaration and nested scope fixed.

        return Pair(Tree(previous), Tree(candidate));

        bool Pair(Region a, Region b)
        {
            if (a.Block is { } block)
                return b.Block != null && Previous(b.Block.OwnerPath) == block.OwnerPath && Sequence(a, b);
            if (b.Block != null) return false;
            if (a.Argument is { } x && b.Argument is { } y)
            {
                if (x.Contract != y.Contract) return false;
                if (x.LambdaPath == null && y.LambdaPath == null && (x.Read != null || y.Read != null) && !SameRead(x, y)) return false;
                if ((x.LambdaPath == null) != (y.LambdaPath == null))
                {
                    if (x.Contract == null || !(x.DirectLambda || y.DirectLambda)) return false;
                    bool terminal = Terminal(previous, x) && Terminal(candidate, y);
                    Unpair(a, b, y.OwnerPath, Evidence.FormalArgument, terminal);
                    return true;
                }
            }
            else if (a.Argument != b.Argument) return false;
            if (a.Children.Count != b.Children.Count) return false;
            int left = a.Begin, right = b.Begin;
            foreach (var (first, second) in a.Children.Zip(b.Children))
            {
                if (first.Path[a.Path.Length..] != second.Path[b.Path.Length..] ||
                    !Fixed(left, first.Begin, right, second.Begin) || !Pair(first, second)) return false;
                left = first.End;
                right = second.End;
            }
            return Fixed(left, a.End, right, b.End);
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

        bool Sequence(Region a, Region b)
        {
            var xs = a.Children;
            var ys = b.Children;
            if (xs.Any(r => r.Member == null) || ys.Any(r => r.Member == null)) return false;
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
            for (int i = shorter.Count - 1, j = longer.Count - 1; i >= 0; i--, j--)
            {
                while (j > indices[i] && !Fits(i, j)) j--;
                if (j != indices[i]) return false;
            }
            string owner = b.Block!.OwnerPath;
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
                if (old.Member!.Call != next.Member!.Call || old.Member.Initializer != next.Member.Initializer) return false;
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
        // call site. Exclude incompatible lexical parents, argument slots and
        // known captures. A changed statement is still checked in full by Pair.
        bool Compatible(Region a, Region b)
        {
            var x = a.Member!;
            var y = b.Member!;
            if (x.Call != y.Call || x.Initializer != y.Initializer) return false;
            if (x.Call == null && previous.Chunks[x.Begin].Syntax != candidate.Chunks[y.Begin].Syntax) return false;
            foreach (var (child, peer) in a.Children.Zip(b.Children))
            {
                if (child.Argument is not { LambdaPath: { } first } left ||
                    peer.Argument is not { LambdaPath: { } second } right) continue;
                if (left.Contract != right.Contract) return false;
                if (oldImage.Environments.TryGetValue((previous.Path, first), out var from) &&
                    newImage.Environments.TryGetValue((candidate.Path, second), out var to) &&
                    (from.Length != to.Length || from.Zip(to).Any(pair =>
                        !pair.First.StartsWith(Parent(x.Path) + "/", StringComparison.Ordinal) &&
                        !pair.Second.StartsWith(Parent(y.Path) + "/", StringComparison.Ordinal) &&
                        pair.First != Previous(pair.Second))))
                    return false;
            }
            return true;
        }

        // A compiler-selected local follows its declaration even when a
        // preceding statement changes both the read and its target's paths.
        bool SameRead(EditValueOperand x, EditValueOperand y) =>
            x.Read != null && y.Read != null && Previous(y.Read) == x.Read;

        bool SameInputs(Region a, Region b)
        {
            var left = a.Children.Where(r => r.Argument is { LambdaPath: null }).ToArray();
            var right = b.Children.Where(r => r.Argument is { LambdaPath: null }).ToArray();
            return left.Length == right.Length &&
                left.Zip(right).All(pair => SameRead(pair.First.Argument!, pair.Second.Argument!));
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
