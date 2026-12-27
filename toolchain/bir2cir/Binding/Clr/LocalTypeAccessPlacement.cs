using DotKt.Bir;
using DotKt.Bir.Lowering;

// A generated entry must be able to name the physical types in its signature.
// A nested private or family-only type imposes the enclosing CLR access scope.
static class LocalTypeAccessPlacement
{
    internal static string Parent(IBirTypeDeclaration type)
        => type.NestedIn.OrDefault() ?? type.SemanticOwner.OrDefault();

    internal static string RequiredScope(IBirTypeDeclaration declaration, Func<string, IBirTypeDeclaration> resolve)
    {
        for (var type = declaration; type != null && Parent(type) is { } enclosing; type = resolve(enclosing))
            if (type.Vis.OrDefault() is "private" or "protected") return enclosing;
        return null;
    }
}
