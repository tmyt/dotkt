using DotKt.Bir;
using DotKt.Bir.Lowering;

static partial class MemberCallSubstitution
{
    // The selected Kotlin declaration and its current lexical operands remain
    // the owning occurrences. This stage alone chooses their CLR call shape;
    // no projected DOM graph is re-read to recover the source decision.
    internal static BirFileDeclaration Apply(BirFileDeclaration root, ReferenceMetadataIndex refs,
        ValueTypeOracle isValue,
        IReadOnlyDictionary<string, string> localPropertyAccessors,
        GenericRepresentationPolicy representations, IReadOnlyDictionary<string, LocalFactory> localFactories,
        IReadOnlySet<string> localDeclarationIds, IReadOnlyDictionary<string, LocalIntrinsic> localIntrinsics,
        Func<string, SourceModuleIndex.Declaration?> selectedDeclaration, SourceGraphRewrite.LocalWrites writes = null,
        IReadOnlyDictionary<string, SupertypeGraph.Def> hierarchy = null)
    {
        _isValue = isValue ?? (_ => false);
        _representations = representations;
        _localFactories = localFactories;
        _localDeclarationIds = localDeclarationIds;
        _localPropertyAccessors = localPropertyAccessors ?? new Dictionary<string, string>();
        RewriteSource(root, refs, new CollectionHelperBinding.CollectionSourceContext(selectedDeclaration), localIntrinsics,
            writes ?? new(root), hierarchy ?? SupertypeGraph.CollectSource([root]));
        return root;
    }

    static BirGraphValue RewriteSource(BirGraphValue node, ReferenceMetadataIndex refs,
        CollectionHelperBinding.CollectionSourceContext context, IReadOnlyDictionary<string, LocalIntrinsic> localIntrinsics,
        SourceGraphRewrite.LocalWrites writes, IReadOnlyDictionary<string, SupertypeGraph.Def> hierarchy)
    {
        if (node is IBirExecutablePayload) return node;
        context.VisitChildren(node, (slot, scope) =>
            slot.Replace(RewriteSource(slot.Value, refs, scope, localIntrinsics, writes, hierarchy)), writes, refs);
        // The lexical walker retained initializer provenance before descending.
        // Only the chosen physical helper, not this transient marker, continues.
        if (node is BirCast cast) cast.DotktProjectedCollection = default;
        if (node is BirCallStatic call) call.DotktProjectedCollection = default;
        return node switch {
            BirNew value => TransformNew(value, refs) as BirGraphValue ?? value,
            BirSpreadConcat value => (BirGraphValue)TransformSpread(value),
            BirCallInstance value => TransformCall(value, refs, context, hierarchy) ?? value,
            BirCallStatic value => TransformCall(value, refs, context, localIntrinsics) ?? value,
            BirStaticFieldGet value => TransformStaticField(value, refs) as BirGraphValue ?? value,
            _ => node,
        };
    }
}
