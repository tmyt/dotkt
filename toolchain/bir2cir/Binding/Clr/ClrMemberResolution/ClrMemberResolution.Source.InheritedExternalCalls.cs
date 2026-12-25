using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ClrMemberResolution
{
    internal static void ResolveInheritedExternalCalls(IReadOnlySet<string> bindingLocalTypes, IReadOnlyList<BirFileDeclaration> roots,
        ReferenceMetadataIndex refs)
    {
        refs = refs ?? throw new ArgumentNullException(nameof(refs));
        var definitions = SupertypeGraph.CollectSource(roots);

        BirGraphValue Walk(BirGraphValue node)
        {
            if (node is IBirExecutablePayload) return node;
            node.VisitOwnChildSlots((_, role, slot) => {
                if (role != BirGenericFrameRole.FrozenSourceFact) slot.Replace(Walk(slot.Value));
            });
            if (node is not BirCallInstance { LocalMethodDefinition: null, MemberRef.IsPresent: false,
                Method.HasValue: true, Sig.HasValue: true } call || call.Sig.Value.Any(type => type == null)
                || SelectedMethod(call.OwnerType.OrDefault(), call.DeclarationId.OrDefault(), call.NativeMethodKey.OrDefault())
                    is not NativeTarget { Owner.DeclarationAssembly: null } target) return node;
            var plan = PlanInheritedExternalCall(bindingLocalTypes, target, call.TypeArgs.OrEmpty().Length,
                definitions, refs);
            if (plan == null) return node;
            BindExternalMethod(call, BirMemberReference.FromPhysical(plan.Reference), plan.Declaration);
            var declared = ResolvedMethodTypeParameters(plan.Declaration, call.TypeArgs.OrEmpty().Length);
            call._resolvedMethodTypeParams = declared == null ? default(OptionalField<BirTypeParameter[]>)
                : OptionalField<BirTypeParameter[]>.Of(declared.Select(parameter => ReferenceMetadataReader.GenericParamSourceDeclaration(parameter, refs)).ToArray());
            // This is the same selected-parameter writer used by referenced
            // binding, with the existing module delegate/carrier authorities.
            StampSourceReferencedDelegateTargets(bindingLocalTypes, refs, call.Args.OrDefault(), call.TypeArgs.OrEmpty(),
                plan);
            return (BirGraphValue)AdaptInheritedGenericResultSource(call);
        }
        foreach (var root in roots) Walk(root);
    }

    static IBirExpression AdaptInheritedGenericResultSource(BirCallInstance call)
    {
        var reference = call.MemberRef.OrDefault();
        var physical = PlanInheritedGenericResult(call.DynRet.OrDefault(), reference?.DeclaringType.OrDefault(),
            reference?.ReturnType.OrDefault(), call.TypeArgs.OrEmpty());
        if (physical == null) return call;
        var logical = call.DynRet.Value;
        call.Ret = BirGraphValue.CopyType(physical);
        call.DynRet = BirGraphValue.CopyType(physical);
        if (call.Sty.HasValue) call.Sty = BirGraphValue.CopyType(physical);
        // The continuing call (and any registered descendant) moves once into
        // the new cast. Its receiver/arguments are not fresh evaluations.
        return new BirCast { Type = BirGraphValue.CopyType(logical), E = OptionalField<IBirExpression>.Of(call) };
    }
}
