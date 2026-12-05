using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ForeignStarProjectionBinding
{
    static IBirExpression RewriteSourceStaticHelper(BirGraphValue node, ReferenceMetadataIndex refs)
    {
        if (node is not BirCallStatic call) return null;
        if (ExactMutableViewDispatch.TryCount(call, refs, out var count)) return count;
        if (ExactMutableViewDispatch.TryListMutation(call, refs, out var mutation)) return mutation;
        if (!call.ProjectedHelperReceiver.HasValue) return null;
        var receiverIndex = call.ProjectedHelperReceiver.Value;
        var arguments = call.Args.OrDefault();
        var typeArguments = call.TypeArgs.OrDefault();
        var signature = call.Sig.OrDefault();
        var owner = call.Owner.OrDefault() as TypeNode.Fqn;
        if (arguments == null || typeArguments == null || signature == null || owner == null
            || receiverIndex < 0 || receiverIndex >= arguments.Length)
            throw new InvalidOperationException("Projected alias helper has no exact static declaration");
        BirMethodDefinition definition;
        if (call.MemberRef.HasValue)
            definition = RuntimeMethodDefinitions.SelectExternal(TypedCirProjection.ProjectMemberReference(call.MemberRef.Value), refs);
        else
        {
            // An authored alias helper may not yet have reached CLR binding.
            // The binding here owns the one selection; the runtime only closes it.
            if (!refs.TryResolveStaticMemberSignature(owner.Name, call.Method.OrDefault(), typeArguments.Length, true,
                    call.CalleeParams.OrDefault() ?? signature, owner.Args, out _, out var declaration, out _,
                    owner.DeclarationAssembly == null ? null : refs.ResolveSelectedType(owner),
                    requireExactDeclaration: true))
                throw new InvalidOperationException("Projected alias helper has no exact static declaration");
            definition = RuntimeMethodDefinitions.SelectExternal(declaration, refs);
        }
        var result = call.Ret.OrDefault()
            ?? throw new InvalidOperationException("Projected alias helper has no declared result");
        var selected = definition.MemberRef.Value;
        if (SignatureValueTypes.Of(selected.ReturnType) is TypeNode.ByRef
            || selected.ParameterTypes.Any(type => SignatureValueTypes.Of(type) is TypeNode.ByRef)
            || signature.Any(type => type is TypeNode.ByRef)
            || signature.Any(type => ContainsByRefLike(type, refs)))
            throw new NotSupportedException("Projected helper reflection cannot preserve managed-reference arguments or results");
        var returnsVoid = SignatureValueTypes.Of(selected.ReturnType) is TypeNode.Fqn { Name: "void" or "System.Void" };
        var invocation = SourceCall(returnsVoid ? "starProjectionInvokeStaticHelperUnit" : "starProjectionInvokeStaticHelper",
            new TypeNode[] { new TypeNode.Fqn("System.Reflection.MethodInfo"), new TypeNode.Array(Type), Int, new TypeNode.Array(AnyN) },
            returnsVoid ? new TypeNode.Fqn("kotlin.Unit") : AnyN,
            definition, SourceArray(Type, typeArguments.Select(SourceClassRef)),
            SourceInteger(receiverIndex), SourceArray(AnyN, arguments));
        return returnsVoid || IsObjectish(result) ? invocation : SourceCast(result, invocation);
    }
}
