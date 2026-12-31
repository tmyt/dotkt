using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Capture once before semantic helper producers rewrite expressions. This is a
// module-fact handoff, not a second graph or a postponed DOM index over new code.
sealed partial class SourceCollectionInputs
{
    internal SourceHelperBinder Helpers { get; }
    internal InnerApplicationOrder Applications { get; }
    internal IReadOnlyDictionary<string, SupertypeGraph.Def> Definitions { get; }
    internal IReadOnlyDictionary<string, string[]> Variances { get; }

    internal SourceCollectionInputs(IReadOnlyList<BirFileDeclaration> roots, ReferenceMetadataIndex references)
    {
        Helpers = new(roots, references);
        Applications = new(roots, references);
        Definitions = SupertypeGraph.CollectSource(roots);
        // At helper selection these are source applications. The paired
        // reference DLL, if present, already uses physical companion slots.
        Variances = roots.SelectMany(root => root.Types.OrEmpty()).Where(type => type.Name.HasValue)
            .ToDictionary(type => type.Name.Value,
                type => type.TypeParams.OrEmpty().Select(row => row.Variance.OrDefault()).ToArray(), StringComparer.Ordinal);
    }
}
