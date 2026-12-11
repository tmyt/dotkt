using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class KotlinCollectionIdentitySynthesis
{
    internal static void ApplyAll(IEnumerable<BirFileDeclaration> roots, ReferenceMetadataIndex refs)
    {
        // Membership and original edges are captured once. The shared BFS must
        // not observe interfaces appended while applying an earlier owner.
        var definitions = new Dictionary<string, Def<IBirTypeDeclaration>>(StringComparer.Ordinal);
        foreach (var owner in roots.SelectMany(root => root.Types.OrEmpty()))
            if (owner.Name.HasValue)
                definitions[owner.Name.Value] = new(owner, owner.Base.OrDefault() as TypeNode.Fqn,
                    owner.Interfaces.OrEmpty().OfType<TypeNode.Fqn>().ToArray());
        var hierarchy = SupertypeGraph.CollectSource(roots);
        foreach (var definition in definitions.Values)
        {
            var selected = SelectIdentities(SupertypeNames(definition, definitions, refs));
            var interfaces = definition.Node.Interfaces.OrEmpty().ToList();
            // This proof belongs to the declaration, before Nothing and the
            // Kotlin/native collection distinction are physically erased. A
            // use-site cast or an empty runtime Count is never such evidence.
            var edges = SupertypeGraph.Reachable(hierarchy[definition.Node.Name.Value], hierarchy, refs,
                    sourceFrames: true, physicalSourceApplications: true)
                .Select(edge => edge.spec).ToArray();
            var mutable = edges.Any(edge => edge.Name is MutableCollection or MutableList or MutableSet or MutableIterable);
            var bottom = edges.Where(edge => edge.Args is { Length: 1 } && NodeType.IsNothing(edge.Args[0])).ToArray();
            if (!mutable && bottom.Any(edge => edge.Name is Collection or List or Set))
                selected = selected.Concat(new[] { bottom.Any(edge => edge.Name == List)
                    ? BottomCollectionNativeViews.BottomList : BottomCollectionNativeViews.BottomCollection }).ToArray();
            foreach (var identity in selected.Select(refs.CompilerRuntimeDeclaration))
                if (!interfaces.OfType<TypeNode.Fqn>().Any(type => refs.SameCarrierDefinition(identity, type)))
                    interfaces.Add(identity);
            if (interfaces.Count != definition.Node.Interfaces.OrEmpty().Length)
                definition.Node.Interfaces = interfaces.ToArray();
        }
    }
}
