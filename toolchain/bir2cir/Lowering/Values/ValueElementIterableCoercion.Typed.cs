using DotKt.Bir;
using DotKt.Bir.Lowering;

static partial class ValueElementIterableCoercion
{
    internal static void Apply(BirFileDeclaration root, ValueTypeOracle isValue,
        Dictionary<string, SupertypeGraph.Def> definitions, ReferenceMetadataIndex refs)
    {
        isValue ??= _ => false;
        // Refresh this file's declarations: synthesis may add classes after
        // the original module snapshot was captured.
        foreach (var entry in SupertypeGraph.CollectSource(new[] { root })) definitions[entry.Key] = entry.Value;
        Walk(root);

        void Walk(BirGraphValue node)
        {
            if (node is IBirExecutablePayload) return;
            if (node is BirCallStatic call)
            {
                // Explicit null and absence both fall through to the selected shape, as in the DOM owner.
                var signature = call.Sig.OrDefault() ?? call.ShapeTypes.OrDefault();
                if (signature != null && call.Args.HasValue && signature.Length == call.Args.Value.Length)
                    for (var index = 0; index < signature.Length; index++)
                    {
                        var argument = call.Args.Value[index];
                        if (BirNodeType.Of(argument as BirGraphNode) is not TypeNode.Fqn source) continue;
                        var target = CastTarget(signature[index], call.TypeArgs.OrDefault(), source, definitions, refs, isValue);
                        if (target == null) continue;
                        var selected = BindEnumerableCast(refs);
                        if (argument is BirGenericStatic previous && previous.MemberRef.OrDefault()?.StructurallyEquals(selected.Reference) == true)
                            continue;
                        call.Args.Value[index] = CastElements(argument, target, selected);
                    }
            }
            // Preserve the original pre-order: newly selected Cast nodes are traversed once, too.
            node.VisitChildren(Walk);
        }
    }

    internal static (BirMemberReference Reference, BirTypeParameter[] Parameters) BindEnumerableCast(ReferenceMetadataIndex refs)
    {
        var input = refs.CoreType("System.Collections.IEnumerable")
            ?? throw new InvalidOperationException("The selected CLR core library has no IEnumerable type");
        var reference = ClrMemberResolution.BindGeneratedStatic(refs,
            new TypeNode.Fqn("System.Linq.Enumerable") { Assembly = "System.Linq" }, "Cast", 1,
            [ReferenceMetadataIndex.ClrDefinitionType(input)], out var declaration);
        return (reference, declaration.GetGenericArguments().Select(refs.SelectedNativeTypeParameter).ToArray());
    }

    internal static BirGenericStatic CastElements(IBirExpression source, TypeNode target,
        (BirMemberReference Reference, BirTypeParameter[] Parameters) selected) => new() {
        Type = ClrMemberResolution.ExactDeclaringOwner(selected.Reference), Method = selected.Reference.Name,
        TypeArgs = new[] { target },
        MemberRef = selected.Reference, ResolvedMemberReturn = selected.Reference.ReturnType,
        _resolvedMethodTypeParams = selected.Parameters,
        Args = new[] { source },
        Sty = FBoundStarProjectionErasure.SubstituteMethodTypeArguments(selected.Reference.ReturnType.Value, [target]),
    };
}
