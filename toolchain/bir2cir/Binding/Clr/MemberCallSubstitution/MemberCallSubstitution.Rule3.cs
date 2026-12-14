using System.Reflection;
using DotKt.Bir;

static partial class MemberCallSubstitution
{
    // Source and materialized callers share this declaration/frame decision.
    // Each owning graph constructs its own expressions from the scalar plan.
    internal sealed record Rule3HelperPlan(TypeNode.Fqn Owner, string Method,
        string DeclarationId, TypeNode[] TypeArgs, TypeNode[] Signature,
        TypeNode[] CalleeParams, TypeNode CalleeReturn, TypeNode Return,
        int? ProjectedHelperReceiver, MemberRefNode MemberRef, MethodInfo PhysicalHelper);

    internal static Rule3HelperPlan PlanRule3Helper(ReferenceMetadataIndex refs,
        TypeNode.Fqn owner, string member, string sourceIdentity, bool instance,
        bool hasReceiver, int suppliedArgumentCount, TypeNode[] declarationSignature,
        TypeNode[] methodTypeArgs, TypeNode knownReturn, TypeNode projectedFallbackReturn,
        IReadOnlySet<string> selectedLocalIds, GenericRepresentationPolicy representations)
    {
        var ownerName = owner.Name;
        var hasInstance = instance && hasReceiver;
        var arity = refs.OwnerArity(owner);
        var classArguments = (owner.Args ?? Array.Empty<TypeNode>()).Where(type => type != null).ToList();
        while (classArguments.Count < arity) classArguments.Add(ObjType);
        var typeArguments = classArguments.Concat(methodTypeArgs ?? Array.Empty<TypeNode>()).ToArray();
        var signature = new List<TypeNode>();
        var opaqueReceiver = false;
        if (hasInstance)
        {
            var frame = refs.TypeFact(owner, null, refs.NullableFrameOf)
                ?? new NullableRepresentationFrame(arity, Array.Empty<int>());
            var receiver = AliasHelperHoist.ReceiverType(owner, frame, representations);
            signature.Add(AliasHelperHoist.RebindRule3Type(receiver, arity));
            var binding = representations.BindingAlias(owner);
            opaqueReceiver = GenericRepresentationPolicy.IsMutableListStorage(binding)
                && receiver is TypeNode.Fqn named
                && AliasVarianceRepresentation.RequiresErasure(named, refs, sourceFrame: frame);
        }
        foreach (var parameter in declarationSignature ?? Array.Empty<TypeNode>())
            signature.Add(AliasHelperHoist.RebindRule3Type(parameter, arity));

        var local = sourceIdentity != null && selectedLocalIds?.Contains(sourceIdentity) == true;
        // The generated declaration ID addresses a live local helper only. An external helper has
        // an exact physical operand below, not a second frontend declaration to be bound later.
        var identity = local ? AliasHelperHoist.DeclarationIdentity(sourceIdentity) : null;
        MethodInfo sourceDefinition = null;
        TypeNode[] calleeParameters = null;
        TypeNode calleeReturn = null;
        if (sourceIdentity != null && !local)
        {
            // Reference metadata owns the exact semantic declaration. Project
            // its helper descriptor using the same class-to-method frame transfer.
            var selected = refs.SelectAliasHelperSource(owner, sourceIdentity);
            sourceDefinition = selected.Definition;
            member = selected.Name;
            var linkage = new List<TypeNode>();
            if (hasInstance) linkage.Add(signature[0]);
            linkage.AddRange(selected.Parameters.Select(parameter => AliasHelperHoist.RebindRule3Type(parameter, arity)));
            calleeParameters = linkage.ToArray();
            calleeReturn = AliasHelperHoist.RebindRule3Type(selected.Return, arity);
        }

        // Keep a concrete caller result, never borrow a callee's open variable.
        // Projected foreign receivers retain their explicit caller result even
        // when it is a type variable; their later physical crossing owns it.
        var result = knownReturn is TypeNode.Tv ? null : knownReturn;
        var projected = instance && ForeignStarProjectionBinding.IsForeignStarType(owner, refs);
        if (projected)
            result = knownReturn ?? projectedFallbackReturn
                ?? throw new InvalidOperationException("Projected alias helper call has no declared result type");
        TypeNode.Fqn helper;
        var needsRuntimeTarget = projected && !opaqueReceiver;
        MemberRefNode reference = null;
        MethodInfo physicalHelper = null;
        if (sourceDefinition != null)
        {
            physicalHelper = refs.SelectedPhysicalAliasHelper(sourceDefinition, sourceIdentity);
            reference = ClrMemberReferences.MemberRefOf(refs, null, physicalHelper, MemberRefNode.Kinds.Method,
                physicalHelper.DeclaringType, null);
            helper = ((TypeNode.Fqn)reference.DeclaringType) with { Assembly = reference.Assembly };
            member = reference.Name;
        }
        else helper = new TypeNode.Fqn(ReferenceMetadataIndex.HelperTypeName(ownerName));
        return new Rule3HelperPlan(helper, member,
            identity, typeArguments.Length == 0 ? null : typeArguments,
            signature.Count >= suppliedArgumentCount + (hasInstance ? 1 : 0) ? signature.ToArray() : null,
            // The callee already accepts an ordinary value; only a native
            // constructed receiver needs runtime slot inference.
            calleeParameters, calleeReturn, result, needsRuntimeTarget ? 0 : null, reference, physicalHelper);
    }
}
