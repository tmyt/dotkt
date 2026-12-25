using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ForeignStarProjectionBinding
{
    static IBirExpression RewriteSourceStaticHelper(BirGraphValue node, ReferenceMetadataIndex refs, SourceHelperBinder sourceHelpers = null)
    {
        if (node is not BirCallStatic call) return null;
        if (call.Args.OrDefault() is [_, BirClassReference, ..] && sourceHelpers?.SelectedCollectionSlot(call) is { } slot)
        {
            if (slot.HasFamily)
            {
                if (ExactMutableViewDispatch.TryFamilyOperation(call, refs, slot, out var operation)) return operation;
            }
            else if (ExactMutableViewDispatch.TryListMutation(call, refs, slot, out var mutation)) return mutation;
        }
        if (!call.ProjectedHelperReceiver.HasValue) return null;
        var receiverIndex = call.ProjectedHelperReceiver.Value;
        var arguments = call.Args.OrDefault();
        var typeArguments = call.TypeArgs.OrDefault();
        var signature = call.Sig.OrDefault();
        var owner = call.Owner.OrDefault() as TypeNode.Fqn;
        if (arguments == null || typeArguments == null || signature == null || owner == null
            || receiverIndex < 0 || receiverIndex >= arguments.Length)
            throw new InvalidOperationException("Projected alias helper has no exact static declaration");
        if (!call.MemberRef.HasValue)
            throw new InvalidOperationException($"Projected alias helper '{owner.Name}.{call.Method.OrDefault()}' has no selected MethodDef");
        var definition = RuntimeMethodDefinitions.SelectExternal(TypedCirProjection.ProjectMemberReference(call.MemberRef.Value), refs);
        var result = call.Ret.OrDefault()
            ?? throw new InvalidOperationException("Projected alias helper has no declared result");
        var selected = definition.MemberRef.Value;
        if (SignatureValueTypes.Of(selected.ReturnType) is TypeNode.ByRef
            || selected.ParameterTypes.Any(type => SignatureValueTypes.Of(type) is TypeNode.ByRef)
            || signature.Any(type => type is TypeNode.ByRef)
            || signature.Any(type => ContainsByRefLike(type, refs)))
            throw new NotSupportedException("Projected helper reflection cannot preserve managed-reference arguments or results");
        var returnsVoid = SignatureValueTypes.IsVoid(SignatureValueTypes.Of(selected.ReturnType));
        var typeToken = refs.PlatformTypeNode("System.Type");
        var invocation = SourceCall(returnsVoid ? "starProjectionInvokeStaticHelperUnit" : "starProjectionInvokeStaticHelper",
            new TypeNode[] { definition.Ret.Value, new TypeNode.Array(typeToken), Int, new TypeNode.Array(AnyN) },
            returnsVoid ? new TypeNode.Fqn("kotlin.Unit") : AnyN,
            definition, SourceArray(typeToken, typeArguments.Select(SourceClassRef)),
            SourceInteger(receiverIndex), SourceArray(AnyN, arguments));
        return returnsVoid || IsObjectish(result) ? invocation : SourceCast(result, invocation);
    }
}
