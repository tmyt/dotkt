using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class FBoundStarProjectionErasure
{
    // This is the pre-carrier clock: CloseOpenOwners has consumed the original
    // lexical bounds, while native proofs and existential allocation have not
    // captured declaration types yet. Late DOM rewriting uses the same rule.
    internal static void NormalizeRedundantProjections(IReadOnlyList<BirFileDeclaration> roots, ReferenceMetadataIndex refs,
        SupertypeGraph.NullableEdgeProjections edges = null)
    {
        // Collect/CollectDefinitions both select the first declaration, unlike
        // SupertypeGraph's last-wins view. Only the declaration's own vector is
        // selected here, exactly as at this physical phase's DOM entry.
        var declarations = new Dictionary<string, IBirTypeDeclaration>(StringComparer.Ordinal);
        foreach (var root in roots)
            foreach (var type in root.Types.OrEmpty())
                if (type.Name.HasValue) declarations.TryAdd(type.Name.Value, type);

        TypeNode.Fqn Normalize(TypeNode.Fqn type)
        {
            if (type.Args is not { Length: > 0 } arguments) return type;
            var facts = type.DeclarationAssembly == null && declarations.TryGetValue(type.Name, out var local)
                ? new ReferenceMetadataIndex.SourceOwnerParameterFacts(local.TypeParams.OrDefault(), null)
                : refs.SourceOwnerParameters(type);
            if (facts.Rows?.Count != arguments.Length) return type;
            return type with { Args = arguments.Select((argument, index) =>
                NormalizeProjectionArgument(argument, facts.Rows[index]?.Variance.OrDefault())).ToArray() };
        }
        void Rewrite(BirGraphValue node)
        {
            if (node is IBirExecutablePayload) return;
            node.VisitChildren(Rewrite);
            // This is a source application rewrite, not an edit of a selected
            // CLR signature. The owning callback supplies the assembly of a
            // MemberRef's declaring application and leaves its open signature intact.
            node.RewriteOwnTypeFieldsInPlace((field, _, type) => {
                if (type == null) return null;
                var projected = SourceDeclarationSignature.RewriteType(type, Normalize);
                if (edges != null && type is TypeNode.Fqn source && projected is TypeNode.Fqn target && source != target)
                {
                    if ((field is "base" or "interfaces") && node is IBirTypeDeclaration owner)
                        edges.Record(owner.Name.Value, source, target);
                    else if (field == "owner" && node is BirOverride edge)
                        edge.SourceOverrideApplication ??= source;
                }
                return projected;
            });
        }
        foreach (var root in roots) Rewrite(root);
    }

    static TypeNode NormalizeProjectionArgument(TypeNode argument, string declarationVariance) =>
        argument is TypeNode.Projection projection && declarationVariance == projection.Variance ? projection.Of : argument;
}
