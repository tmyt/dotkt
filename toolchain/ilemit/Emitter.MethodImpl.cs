using System.Reflection;
using System.Reflection.Emit;
using DotKt.Bir;
using DotKt.Cir;

sealed partial class Emitter
{
    void WireInterfaceMethodImpls(TypeInfo type)
    {
        _curTypeParams = EffectiveTps(type);
        Dictionary<MemberRefNode, MethodBuilder> externalSlots = null;
        Dictionary<(TypeNode Owner, MethodInfo Declaration), MethodBuilder> localSlots = null;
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
                    MethodInfo declaration;
                    if (impl.MemberRef.HasValue)
                    {
                        // Exactly the reference attached to this implementing MethodDef, with its open signature
                        // and its declaring interface application. No search through the implemented interfaces.
                        var reference = impl.MemberRef.Value;
                        if (reference.Kind != MemberRefNode.Kinds.Method || reference.Name != impl.Member
                            || reference.GenericArity != impl.Arity || reference.DeclaringType is not TypeNode.Fqn referencedOwner
                            || owner != (referencedOwner with { Assembly = reference.Assembly }))
                            throw new InvalidOperationException($"ilemit: interface MethodImpl disagrees with its selected reference: {reference.Describe()}");
                        if (!OneBody(externalSlots ??= new(), reference, body)) continue;
                        declaration = RequiredRef<MethodInfo>(reference, "an external interface MethodImpl");
                        if (!UnwrapSignatureView(declaration).DeclaringType.IsInterface || declaration.IsStatic)
                            throw new InvalidOperationException($"ilemit: interface MethodImpl target is not an interface instance method: {reference.Describe()}");
                        var parameters = ParametersOf(declaration).Select(parameter => parameter.ParameterType).ToArray();
                        if (!_mparams.TryGetValue(body, out var bodyParameters) || parameters.Length != bodyParameters.Length
                            || !bodyParameters.Zip(parameters, SlotParamMatches).All(equal => equal)
                            || !SlotParamMatches(body.ReturnType, ReturnTypeOf(declaration)))
                            throw new InvalidOperationException($"ilemit: interface MethodImpl body '{type.TB}.{name}' does not match {reference.Describe()}");
                    }
                    else
                    {
                        if (EmittedMemberOwner(owner) is not { IsInterface: true } local)
                            throw new InvalidOperationException($"ilemit: external interface MethodImpl '{owner.Name}.{impl.Member}' has no selected reference");
                        var closed = InterfaceOwnerType(owner, out _);
                        var candidates = local.Def.DeclaredMethods.Where(slot =>
                            !slot.Static && !slot.ClrInterfaceSlotBridge.OrDefault() && slot.Name == impl.Member
                            && DeclaredMethodArity(slot) == impl.Arity
                            && slot.Params.Select(p => SubstTv(p.Type, owner.Args)).SequenceEqual(impl.Params)
                            && SubstTv(slot.Ret, owner.Args) == impl.Ret
                            && DescriptorTypeParamsMatch(impl, slot, owner.Args)).ToArray();
                        if (candidates.Length != 1 || !local.MethodsBySig.TryGetValue(
                                DefinitionSigKey(impl.Member, candidates[0]), out var selected))
                            throw new InvalidOperationException($"ilemit: local interface MethodImpl '{owner.Name}.{impl.Member}' has no unique stated declaration");
                        if (!OneBody(localSlots ??= new(), (owner, selected), body)) continue;
                        declaration = owner.Args is { Length: > 0 } ? AnchorMethod(closed, selected) : selected;
                    }
                    WireMethodOverride(type.TB, body, declaration);
                }
            }
            finally { _curMethodParams = null; }
        }

        bool OneBody<TKey>(Dictionary<TKey, MethodBuilder> slots, TKey key, MethodBuilder body)
        {
            if (slots.TryAdd(key, body)) return true;
            if (ReferenceEquals(slots[key], body)) return false;
            throw new InvalidOperationException($"ilemit: distinct bodies implement the same interface MethodImpl {key} on '{type.TB}'");
        }
    }
}
