using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class PublishedApiTypeVisibilityLowering
{
    internal static (string Visibility, string Enclosing) SourceScope(IBirTypeDeclaration declaration) =>
        (ResolveVisibility(declaration), declaration.SemanticOwner.OrDefault() ?? declaration.NestedIn.OrDefault());

    internal static bool IsNonPublicSourceType(string name, IReadOnlyDictionary<string, (string Visibility, string Enclosing)> scopes)
    {
        for (var owner = name; owner != null && scopes.TryGetValue(owner, out var scope); owner = scope.Enclosing)
            if (scope.Visibility is not (null or "public")) return true;
        return false;
    }

    // The current owning declaration vocabulary is flat. Run after synthesis
    // and immediately before TypeOwnershipLowering selects CLR nesting.
    internal static void ApplyAll(IEnumerable<BirFileDeclaration> roots)
    {
        foreach (var root in roots)
            foreach (var type in root.Types.OrEmpty())
            {
                var visibility = ResolveVisibility(type);
                if (visibility == null) continue;
                if (visibility != type.Vis.OrDefault()) RoundtripMetadata.PreserveTypeVisibility(type);
                type.Vis = visibility;
            }
    }
}
