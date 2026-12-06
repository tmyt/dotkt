using System.Reflection;
using System.Reflection.Emit;
using DotKt.Bir;
using DotKt.Cir;

sealed partial class Emitter
{
    void WireInterfaceMethodImpls(TypeInfo type)
    {
        _curTypeParams = EffectiveTps(type);
        Dictionary<MethodInfo, List<(Type Owner, MethodBuilder Body)>> slots = null;
        foreach (var method in type.Def.DeclaredMethods)
        {
            if (!method.ClrInterfaceImpls.HasValue) continue;
            var name = PhysicalMethodName(method);
            if (!type.MethodsBySig.TryGetValue(DefinitionSigKey(name, method), out var body))
                throw new InvalidOperationException($"ilemit: interface MethodImpl body '{type.TB}.{name}' is absent");
            _curMethodParams = _methodTypeParams.GetValueOrDefault(body);
            try
            {
                foreach (var impl in method.ClrInterfaceImpls.Value)
                {
                    if (impl.Owner is not TypeNode.Fqn owner)
                        throw new InvalidOperationException("ilemit: interface MethodImpl owner must be an FQN");
                    if (DeclaredMethodArity(method) != impl.Arity || method.Static)
                        throw new InvalidOperationException($"ilemit: interface MethodImpl body '{type.TB}.{name}' has a different arity or calling convention");
                    MethodInfo definition;
                    MethodInfo declaration;
                    var closed = InterfaceOwnerType(owner, out _);
                    if (impl.MemberRef.HasValue)
                    {
                        // Exactly the reference attached to this implementing MethodDef, with its open signature
                        // and its declaring interface application. No search through the implemented interfaces.
                        var reference = impl.MemberRef.Value;
                        if (reference.Kind != MemberRefNode.Kinds.Method || !StringComparer.Ordinal.Equals(reference.Name, impl.Member)
                            || reference.GenericArity != impl.Arity || reference.DeclaringType is not TypeNode.Fqn referencedOwner
                            || !SlotParamMatches(closed, InterfaceOwnerType(referencedOwner with { Assembly = reference.Assembly }, out _)))
                            throw new InvalidOperationException($"ilemit: interface MethodImpl disagrees with its selected reference: {reference.Describe()}");
                        definition = (MethodInfo)ResolveMemberRef(reference);
                        if (!definition.DeclaringType.IsInterface || definition.IsStatic)
                            throw new InvalidOperationException($"ilemit: interface MethodImpl target is not an interface instance method: {reference.Describe()}");
                        // The exact reference has already been checked against the open MethodDef. Use its CIR
                        // signature to validate the closed slot without the lossy reflection function-pointer view.
                        var parameters = (reference.ParameterTypes ?? []).Select(t => MapSignatureSlot(SubstTv(t, referencedOwner.Args))).ToArray();
                        var result = MapSignatureSlot(SubstTv(reference.ReturnType, referencedOwner.Args));
                        if (!MatchSlots(parameters, impl.Params.Select(MapSignatureSlot).ToArray()) || !MatchSlot(result, MapSignatureSlot(impl.Ret)))
                            throw new InvalidOperationException($"ilemit: interface MethodImpl closed signature disagrees with {reference.Describe()}");
                        if (!MatchBody(body, parameters, result))
                            throw new InvalidOperationException($"ilemit: interface MethodImpl body '{type.TB}.{name}' does not match {reference.Describe()}");
                        declaration = (MethodInfo)Sanction(AnchorOnUseSite(definition, reference));
                    }
                    else
                    {
                        if (EmittedMemberOwner(owner) is not { IsInterface: true } local)
                            throw new InvalidOperationException($"ilemit: external interface MethodImpl '{owner.Name}.{impl.Member}' has no selected reference");
                        // member-lookup-residual: resolve the stated slot on the local type under construction (#395).
                        var candidates = local.Def.DeclaredMethods.Where(slot =>
                            !slot.Static && !slot.ClrInterfaceSlotBridge.OrDefault() && slot.Name == impl.Member
                            && DeclaredMethodArity(slot) == impl.Arity
                            && slot.Params.Select(p => SubstTv(p.Type, owner.Args)).SequenceEqual(impl.Params)
                            && SubstTv(slot.Ret, owner.Args) == impl.Ret
                            && DescriptorTypeParamsMatch(impl, slot, owner.Args)).ToArray();
                        if (candidates.Length != 1 || !local.MethodsBySig.TryGetValue(
                                DefinitionSigKey(impl.Member, candidates[0]), out var selected))
                            throw new InvalidOperationException($"ilemit: local interface MethodImpl '{owner.Name}.{impl.Member}' has no unique stated declaration");
                        definition = selected;
                        declaration = owner.Args is { Length: > 0 } ? AnchorMethod(closed, selected) : selected;
                    }
                    slots ??= new();
                    if (!slots.TryGetValue(definition, out var applications)) slots[definition] = applications = [];
                    var prior = applications.FindIndex(application => SlotParamMatches(application.Owner, closed));
                    if (prior >= 0)
                    {
                        if (ReferenceEquals(applications[prior].Body, body)) continue;
                        throw new InvalidOperationException($"ilemit: distinct bodies implement the same interface MethodImpl {definition} on '{type.TB}'");
                    }
                    applications.Add((closed, body));
                    WireMethodOverride(type.TB, body, declaration);
                }
            }
            finally { _curMethodParams = null; }
        }

        // Re-mapping a generic modifier can allocate a different TypeBuilderInstantiation for the same slot.
        bool MatchModifiers(Type[] left, Type[] right) => left.Length == right.Length
            && left.Zip(right, SlotParamMatches).All(equal => equal);
        bool MatchSlot(DeclaredSignatureSlot left, DeclaredSignatureSlot right) => SlotParamMatches(left.Type, right.Type)
            && MatchModifiers(left.Required, right.Required) && MatchModifiers(left.Optional, right.Optional);
        bool MatchSlots(DeclaredSignatureSlot[] left, DeclaredSignatureSlot[] right) => left.Length == right.Length
            && left.Zip(right, MatchSlot).All(equal => equal);
        bool MatchBody(MethodBuilder body, DeclaredSignatureSlot[] parameters, DeclaredSignatureSlot result) =>
            _declaredMethodSignatures.TryGetValue(body, out var signature)
                ? MatchSlots(parameters, signature.Parameters) && MatchSlot(result, signature.Return)
                : _mparams.TryGetValue(body, out var plain) && parameters.Length == plain.Length
                    && parameters.Zip(plain, (slot, actual) => !slot.HasModifiers && SlotParamMatches(slot.Type, actual)).All(equal => equal)
                    && !result.HasModifiers && SlotParamMatches(result.Type, body.ReturnType);
    }
}
