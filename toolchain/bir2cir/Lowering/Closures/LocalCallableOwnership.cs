using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// A lifted sibling can use a local callable even if the inline literal that
// contains its declaration is discarded. Keep that declaration in the
// closest retained expression; only its call sites execute anything.
static class LocalCallableOwnership
{
    abstract class Path
    {
        internal abstract Path Parent { get; }
    }

    sealed class Template(Path enclosing, BirGraphSlot anchor) : Path
    {
        internal override Path Parent => enclosing;
        internal BirGraphSlot Anchor { get; } = anchor;
    }

    sealed class Declaration(BirLocalFunction local, BirSourceRegion region, Path enclosing) : Path
    {
        internal BirLocalFunction Local { get; } = local;
        internal BirSourceRegion Region { get; } = region;
        internal Template Destination { get; set; }
        // Uses in the moved body now cross the original template's boundary
        // as well. Following this edge closes mutually recursive groups.
        internal override Path Parent => Destination != null ? Destination.Parent : enclosing;
    }

    static bool IsInside(Path path, Template template)
    {
        for (; path != null; path = path.Parent)
            if (ReferenceEquals(path, template)) return true;
        return false;
    }

    internal static BirGraphValue AnchorShared(BirGraphValue root, IReadOnlyList<BirFunctionDeclaration> lifts = null)
    {
        var declarations = new Dictionary<string, Declaration>(StringComparer.Ordinal);
        var uses = new List<(string Id, Path Path)>();
        var current = root;
        Walk(root, new BirGraphSlot(() => current, next => current = next), null, null);
        foreach (var lift in lifts ?? [])
            Walk(lift, null, null, null);

        bool changed;
        do
        {
            changed = false;
            foreach (var (id, path) in uses)
            {
                if (!declarations.TryGetValue(id, out var declaration)) continue;
                // Move outside the outermost copy that does not own this use.
                // Retain any inner copies that only select their own declarations.
                Template escaping = null;
                for (var enclosing = declaration.Parent; enclosing != null; enclosing = enclosing.Parent)
                    if (enclosing is Template template && !IsInside(path, template)) escaping = template;
                if (escaping == null) continue;
                declaration.Destination = escaping;
                changed = true;
            }
        } while (changed);

        Dictionary<BirSourceRegion, HashSet<BirLocalFunction>> regions = null;
        Dictionary<BirGraphSlot, List<IBirStatement>> anchors = null;
        foreach (var declaration in declarations.Values)
        {
            if (declaration.Destination is not { } destination) continue;
            regions ??= new();
            if (!regions.TryGetValue(declaration.Region, out var moved))
                regions.Add(declaration.Region, moved = new(ReferenceEqualityComparer.Instance));
            moved.Add(declaration.Local);
            anchors ??= new();
            if (!anchors.TryGetValue(destination.Anchor, out var shared))
                anchors.Add(destination.Anchor, shared = new());
            shared.Add(declaration.Local);
        }
        if (anchors == null) return current;
        foreach (var (region, moved) in regions)
            (region.ReplaceStatements ?? throw new InvalidOperationException("A lexical statement vector has no owning setter"))(
                region.Statements.Where(s => s is not BirLocalFunction local || !moved.Contains(local)).ToArray());
        foreach (var (anchor, shared) in anchors)
        {
            var expression = anchor.Value;
            anchor.Replace(new BirValueBlock {
                Stmts = shared.ToArray(),
                Result = OptionalField<IBirExpression>.Of((IBirExpression)expression),
                // An inline call's RetType is in the callee's open frame.
                // The result of expanding it supplies the caller-frame type.
                Type = expression is not BirCallInline && expression.ResultTypeStamp is { } type
                    ? OptionalField<TypeNode>.Of(type) : default,
            });
        }
        return current;

        void Walk(BirGraphValue node, BirGraphSlot? slot, Path path, BirGraphSlot? enclosing)
        {
            if (node == null || node is IBirExecutablePayload or BirDefaultCarrier) return;
            var anchor = node is IBirExpression and not BirInlineLambda ? slot ?? enclosing : enclosing;
            var bodyPath = node is BirInlineLambda && anchor is { } owner ? new Template(path, owner) : path;
            var id = node switch {
                BirCallLocal call => call.Id.OrDefault(),
                BirLocalFunctionReference reference => reference.Id.OrDefault(),
                _ => null,
            };
            if (id != null) uses.Add((id, path));
            // A literal's construction operands belong to its caller; only
            // the statement/result region is eligible for duplication.
            node.VisitSourceChildren(child => Walk(child.Value, child, path, anchor), source => {
                foreach (var statement in source.Statements)
                {
                    var statementPath = bodyPath;
                    if (statement is BirLocalFunction { Id.HasValue: true } function)
                    {
                        var declaration = new Declaration(function, source, bodyPath);
                        if (!declarations.TryAdd(function.Id.Value, declaration))
                            throw new InvalidOperationException($"duplicate BIR local function declaration id '{function.Id.Value}'");
                        statementPath = declaration;
                    }
                    Walk((BirGraphValue)statement, null, statementPath, anchor);
                }
                if (source.Result is { } result) Walk(result.Value, result, bodyPath, anchor);
            });
        }
    }
}
