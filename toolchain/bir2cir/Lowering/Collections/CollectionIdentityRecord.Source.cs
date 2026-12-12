using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class CollectionIdentityRecord
{
    internal static void RecordAliasedInterfaces(IEnumerable<BirFileDeclaration> files, ReferenceMetadataIndex references)
    {
        var context = new BirTypeLowering.PhysicalTypeContext(references, includeFrames: false);
        // Only a many-to-one binding loses the choice of protocol. Leave the existing
        // import policy for unrelated, uniquely bound classifiers alone. Each aliased classifier counts once, however
        // many references (twins included) declare it.
        var shared = references.Assemblies
            .SelectMany(assembly => assembly.DotKt.AliasesByTypeDef.Select(row =>
                (Classifier: ReferenceDotKtMetadata.CanonicalSpelling(row.Key), Target: row.Value.Name)))
            .Distinct().GroupBy(row => row.Target, StringComparer.Ordinal)
            .Where(group => group.Skip(1).Any()).Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var declaration in files.SelectMany(file => file.Types.OrEmpty()))
        {
            var edges = new List<TypeNode>();
            var bindings = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var edge in declaration.Interfaces.OrEmpty().OfType<TypeNode.Fqn>())
            {
                string target;
                var alias = context.Alias(edge);
                if (alias != null && shared.Contains(alias))
                    target = alias + (edge.Args is { Length: > 0 } args
                        && (!BirTypeLowering.AliasHeadRequiresSourceIdentity(edge.Name, alias)
                            || BirTypeLowering.ProjectedAliasHasReifiedGenericHead(edge.Name, alias, args, context))
                        ? "`" + args.Length : "");
                else if (edge.Classifier != null && shared.Contains(ReferenceMetadataReader.BareOwnerFqn(edge.Name)))
                    target = edge.Name; // Exact CLR declaration selected by Kotlin, not its default collection projection.
                else continue;
                bindings[edge.Name] = target;
                edges.Add(BirGraphValue.CopyType(edge));
            }
            if (edges.Count == 0) continue;
            var node = (BirGraphValue)declaration;
            var facts = NullableRepresentationViews.TypeFacts(node) ?? SourceTypeFacts.Empty;
            NullableRepresentationViews.SetTypeFacts(node, facts.Merge(null, edges, null).WithInterfaceAliasTargets(bindings));
        }
    }

    internal static void RecordTypeEdges(BirFileDeclaration file)
    {
        foreach (var declaration in file.Types.OrEmpty())
        {
            var baseType = declaration.Base.OrDefault();
            if (baseType == null || !ContainsNestedReadonly(baseType)) baseType = null;
            var interfaces = declaration.Interfaces.OrEmpty().Where(type => ContainsNestedReadonly(type)
                || type is TypeNode.Fqn { Name: "kotlin.collections.MutableCollection"
                    or "kotlin.collections.MutableList" or "kotlin.collections.MutableSet" })
                .Select(BirGraphValue.CopyType).ToArray();
            // This record owns only declared rows, not a captured-parameter
            // prefix or the independently frozen nullable companion frame.
            var bounds = new Dictionary<int, TypeNode[]>();
            var parameters = declaration.TypeParams.OrEmpty();
            for (var index = 0; index < parameters.Length; index++)
                if (parameters[index].Constraints.HasValue && parameters[index].Constraints.Value.Any(ContainsNestedReadonly))
                    bounds[index] = parameters[index].Constraints.Value.Select(BirGraphValue.CopyType).ToArray();
            var node = (BirGraphValue)declaration;
            var before = NullableRepresentationViews.TypeFacts(node);
            var after = (before ?? SourceTypeFacts.Empty).Merge(BirGraphValue.CopyType(baseType), interfaces, bounds);
            if (!ReferenceEquals(after, before ?? SourceTypeFacts.Empty))
                NullableRepresentationViews.SetTypeFacts(node, after);
        }
    }
}
