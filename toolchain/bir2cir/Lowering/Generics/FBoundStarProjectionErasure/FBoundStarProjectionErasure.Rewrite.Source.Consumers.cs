using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class FBoundStarProjectionErasure
{
    internal static BirGraphValue BindSourceNormalizedNode(BirGraphValue node, SourceRewriteState state)
    {
        node = BindProjectedArrayReadSource(node, state);
        node = BindProjectedArrayGenericCallSource(node, state);
        node = BindProjectedFieldStorageSource(node, state);
        return BindInheritedStarMemberSource(node, state);
    }

    internal static BirGraphValue BindSourceConsumerNode(BirGraphValue node, SourceRewriteState state)
    {
        node = BindProjectedArrayReadSource(node, state);
        node = BindProjectedArrayGenericCallSource(node, state);
        BindCarrierArgumentMergeSource(node, state);
        node = BindDeclarationCarrierResultSource(node, state);
        return BindInheritedStarMemberSource(node, state);
    }

    static void BindProjectedConstraintMemberSource(BirGraphValue node,
        IReadOnlyList<BirTypeParameter> typeParameters, IReadOnlyList<BirTypeParameter> methodParameters,
        SourceRewriteState state)
    {
        if (node is not (BirCallInstance or BirNewBoundDelegate)) return;
        var call = new SourceMemberUse(node);
        if (call.Owner is not TypeNode.Fqn selected
            || SourceCarrierExpressionType(call.Receiver as BirGraphValue) is not TypeNode.Tv receiver) return;
        var matches = new Dictionary<string, TypeNode.Fqn>(StringComparer.Ordinal);
        VisitConstraintBounds(receiver, typeParameters, methodParameters, bound => {
            var arguments = state.ProjectArguments(bound, selected);
            if (arguments == null || !arguments.Any(ContainsExistentialProjection)) return;
            var view = selected with { Args = arguments.ToArray() };
            matches.TryAdd(SupertypeGraph.TypeKey(view), view);
        });
        if (matches.Count > 1) throw new InvalidOperationException($"projected generic constraint gives ambiguous owner views for `{selected.Name}`");
        if (matches.Count == 1) call.Owner = matches.Values.Single();
    }

    internal static void VisitConstraintBounds(TypeNode.Tv receiver, IReadOnlyList<BirTypeParameter> typeParameters,
        IReadOnlyList<BirTypeParameter> methodParameters, Action<TypeNode.Fqn> visitBound)
    {
        var seen = new HashSet<(string, int)>();
        void Visit(TypeNode type)
        {
            if (type is TypeNode.Tv variable)
            {
                var parameters = variable.Scope == "type" ? typeParameters : variable.Scope == "method" ? methodParameters : null;
                if (parameters == null || variable.I < 0 || variable.I >= parameters.Count || !seen.Add((variable.Scope, variable.I))) return;
                foreach (var constraint in parameters[variable.I].Constraints.OrEmpty().Concat(parameters[variable.I].ErasedInnerConstraints.OrEmpty())) Visit(constraint);
                return;
            }
            if (type is TypeNode.Fqn bound) visitBound(bound);
        }
        Visit(receiver);
    }

    static BirGraphValue BindDeclarationCarrierResultSource(BirGraphValue node, SourceRewriteState state)
    {
        if (node is not (BirCallStatic or BirCallInstance) || node.DeclarationIdentityFact.OrDefault() is not string identity
            || SourceSelectedOwner(node) is not TypeNode.Fqn owner) return node;
        var arguments = node.ApplicationTypeArguments.OrEmpty();
        var declared = owner.DeclarationAssembly == null
            && state.Demand.Preparation.Bindings.SourceLocalDeclarations.TryGetValue((owner.Name, identity), out var selected)
            ? (selected.Source as BirFunctionDeclaration)?.Ret.OrDefault()
            : state.References.SelectedCarrierInvocationResult(identity, owner, arguments.Length, node is BirCallStatic);
        if (declared == null) return node;
        var result = SubstituteDeclarationTypeArguments(declared, owner.Args ?? Array.Empty<TypeNode>(), arguments);
        var semantic = node.ResultTypeStamp;
        return IsExistentialPhysicalCarrier(result, state.Owners, state.References) && semantic != null && result != semantic
            ? state.AlignExistential((IBirExpression)node, result, semantic) : node;
    }

    static void BindCarrierArgumentMergeSource(BirGraphValue node, SourceRewriteState state)
    {
        var signature = node switch {
            BirCallStatic value => value.Sig.OrDefault() ?? value.ShapeTypes.OrDefault() ?? value.ResolvedMemberParams.OrDefault(),
            BirCallInstance value => value.Sig.OrDefault() ?? value.ShapeTypes.OrDefault() ?? value.ResolvedMemberParams.OrDefault(),
            BirGenericStatic value => value.ResolvedMemberParams.OrDefault(),
            BirGenericInstance value => value.ResolvedMemberParams.OrDefault(),
            BirNew value => value.ResolvedMemberParams.OrDefault(),
            _ => null,
        };
        var arguments = SourceArguments(node);
        if (signature == null || arguments == null || signature.Length != arguments.Length) return;
        var owner = node switch {
            BirGenericStatic value => value.Type.OrDefault() as TypeNode.Fqn,
            BirGenericInstance value => value.Type.OrDefault() as TypeNode.Fqn,
            BirNew value => value.Type.OrDefault() as TypeNode.Fqn,
            _ => SourceSelectedOwner(node) as TypeNode.Fqn,
        };
        var methodArguments = node.ApplicationTypeArguments.OrEmpty();
        for (var index = 0; index < arguments.Length; index++)
            if (arguments[index] is BirConditional or BirValueBlock
                && StripSourceNullability(SourceCarrierExpressionType((BirGraphValue)arguments[index])) is TypeNode.Fqn semantic
                && SubstituteDeclarationTypeArguments(signature[index], owner?.Args ?? Array.Empty<TypeNode>(), methodArguments) is TypeNode.Fqn physical
                && state.Projection.IsCarrierOf(semantic, physical))
                arguments[index] = RetypeSourceCovariantResult(arguments[index], semantic, physical, state);
    }
}
