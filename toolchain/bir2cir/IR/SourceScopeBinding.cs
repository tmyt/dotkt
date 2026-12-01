using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// A method's lexical range becomes an expression range when its body is spliced.
// Move the authored boundaries; do not add a return-value spill just to close debug metadata.
static class SourceScopeBinding
{
    internal static int LastExecutable(IReadOnlyList<IBirStatement> statements)
    {
        for (var index = statements.Count - 1; index >= 0; index--)
            if (statements[index] is not BirSourcePoint) return index;
        return -1;
    }

    internal static BirSourcePoint Boundary(string id, bool enter) => new() {
        Scope = new BirSourceScope { Id = id, Enter = enter },
    };

    internal static void BeginLifted(BirValueBlock block, List<IBirStatement> prefix)
    {
        if (block?.SourceScope.HasValue == true && !block.SourceScopeContinuation.OrDefault())
            prefix.Add(Boundary(block.SourceScope.Value, true));
    }

    internal static IBirExpression FinishLifted(BirValueBlock block, IBirExpression result) =>
        block?.SourceScope.HasValue == true ? new BirValueBlock {
            Type = block.Type, Stmts = Array.Empty<IBirStatement>(), Result = OptionalField<IBirExpression>.Of(result),
            SourceScope = block.SourceScope, SourceScopeContinuation = true,
        } : result;

    internal static IBirExpression Value(IBirExpression expression)
    {
        while (expression is BirValueBlock { SourceScope.HasValue: true, Result.HasValue: true } block
            && block.SourceScopeContinuation.OrDefault() && block.Stmts.OrEmpty().Length == 0)
            expression = block.Result.Value;
        return expression;
    }

    // A real outlining boundary owns two physical frames, even when both retain
    // the same source lexical scope. Borrowed inputs become parameters, not locals.
    internal static (IBirExpression Caller, IBirStatement[] Helper) Outline(
        IBirStatement[] before, IBirExpression replacement, IBirStatement[] suffix)
    {
        var active = new List<string>();
        foreach (var statement in before) Visit((BirGraphValue)statement);
        foreach (var id in active.AsEnumerable().Reverse())
            replacement = new BirValueBlock { Stmts = Array.Empty<IBirStatement>(), Result = OptionalField<IBirExpression>.Of(replacement),
                SourceScope = id, SourceScopeContinuation = true };
        return (replacement, active.Select(id => (IBirStatement)Boundary(id, true)).Concat(suffix).ToArray());

        void Exit(string id)
        {
            if (active.Count == 0 || active[^1] != id)
                throw new InvalidOperationException("Mismatched source scope at outlining boundary: " + id);
            active.RemoveAt(active.Count - 1);
        }
        void Visit(BirGraphValue node)
        {
            if (node == null || node is IBirExecutablePayload or BirFunctionDeclaration or IBirTypeDeclaration) return;
            if (node is BirSourcePoint { Scope.HasValue: true } point)
            {
                if (point.Scope.Value.Enter.Value) active.Add(point.Scope.Value.Id.Value);
                else Exit(point.Scope.Value.Id.Value);
                return;
            }
            var block = node as BirValueBlock;
            if (block?.SourceScope.HasValue == true && !block.SourceScopeContinuation.OrDefault())
                active.Add(block.SourceScope.Value);
            var currentFrame = new HashSet<BirGraphValue>(ReferenceEqualityComparer.Instance);
            node.VisitCurrentFrameSlots(slot => currentFrame.Add(slot.Value));
            node.VisitSourceChildren((_, _, slot) => { if (currentFrame.Contains(slot.Value)) Visit(slot.Value); }, region => {
                foreach (var statement in region.Statements)
                    if (currentFrame.Contains((BirGraphValue)statement)) Visit((BirGraphValue)statement);
                if (region.Result is { } result && currentFrame.Contains(result.Value)) Visit(result.Value);
            });
            if (block?.SourceScope.HasValue == true) Exit(block.SourceScope.Value);
        }
    }

    // The same IL local in a later invocation of a state machine has no value
    // from the preceding invocation. End those physical ranges at the authored
    // resume label, then reopen only the lexical ranges for subsequent declarations.
    internal static IBirStatement[] SplitRangesAtLabels(IBirStatement[] statements, IReadOnlySet<int> labels,
        Func<BirGraphValue, bool> deferredFrame)
    {
        var scopes = new List<string>();
        var body = new BirBlock { Body = statements };
        Visit(body);
        if (scopes.Count != 0) throw new InvalidOperationException("Unclosed source scope in resumed frame");
        return body.Body.Value;

        void Pop(string id)
        {
            if (scopes.Count == 0 || scopes[^1] != id)
                throw new InvalidOperationException("Mismatched source scope in resumed frame: " + id);
            scopes.RemoveAt(scopes.Count - 1);
        }

        void Visit(BirGraphValue node)
        {
            if (node == null || node is IBirExecutablePayload or BirFunctionDeclaration or IBirTypeDeclaration) return;
            if (deferredFrame(node))
            {
                node.VisitCurrentFrameSlots(slot => Visit(slot.Value));
                return;
            }
            if (node is BirSourcePoint { Scope.HasValue: true } point)
            {
                if (point.Scope.Value.Enter.Value) scopes.Add(point.Scope.Value.Id.Value);
                else Pop(point.Scope.Value.Id.Value);
                return;
            }
            var block = node as BirValueBlock;
            if (block?.SourceScope.HasValue == true && !block.SourceScopeContinuation.OrDefault())
                scopes.Add(block.SourceScope.Value);
            node.VisitSourceChildren((_, _, slot) => Visit(slot.Value), region => {
                List<IBirStatement> changed = null;
                for (var index = 0; index < region.Statements.Length; index++)
                {
                    var statement = region.Statements[index];
                    if (statement is BirLabel label && labels.Contains(label.Id.Value) && scopes.Count != 0)
                    {
                        changed ??= new(region.Statements[..index]);
                        changed.AddRange(scopes.AsEnumerable().Reverse().Select(id => Boundary(id, false)));
                        changed.Add(statement);
                        changed.AddRange(scopes.Select(id => Boundary(id, true)));
                    }
                    else changed?.Add(statement);
                    Visit((BirGraphValue)statement);
                }
                if (changed != null)
                    (region.ReplaceStatements ?? throw new InvalidOperationException("Resume range has no owning statement vector"))(changed.ToArray());
                if (region.Result is { } result) Visit(result.Value);
            });
            if (block?.SourceScope.HasValue == true) Pop(block.SourceScope.Value);
        }
    }

    internal static BirValueBlock InlineBody(IBirStatement[] statements)
    {
        if (statements.LastOrDefault() is BirSourcePoint { Span.IsPresent: false, Scope.HasValue: true } end
            && !end.Scope.Value.Enter.Value)
        {
            var id = end.Scope.Value.Id.Value;
            var start = Array.FindIndex(statements, statement => statement is BirSourcePoint {
                Span.IsPresent: false, Scope.HasValue: true } point && point.Scope.Value.Enter.OrDefault()
                && point.Scope.Value.Id.OrDefault() == id);
            if (start >= 0)
                return new BirValueBlock { SourceScope = id,
                    Stmts = statements.Where((_, index) => index != start && index != statements.Length - 1).ToArray() };
        }
        return new BirValueBlock { Stmts = statements };
    }
}
