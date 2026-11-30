using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// A method's lexical range becomes an expression range when its body is spliced.
// Move the authored boundaries; do not add a return-value spill just to close debug metadata.
static class SourceScopeBinding
{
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
