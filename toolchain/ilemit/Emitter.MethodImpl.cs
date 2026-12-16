using System.Reflection;
using System.Reflection.Emit;
using DotKt.Bir;
using DotKt.Cir;

sealed partial class Emitter
{
    DeclaredMethodSignature Signature(MethodBuilder method) =>
        _declaredMethodSignatures.TryGetValue(method, out var signature) ? signature :
            new(new(method.ReturnType, [], []), _mparams[method].Select(type => new DeclaredSignatureSlot(type, [], [])).ToArray());

    void WireMethodImpls(TypeInfo type)
    {
        _curTypeParams = EffectiveTps(type);
        Dictionary<(Module Module, int Token, MethodBuilder Local), List<(Type Owner, MethodBuilder Body)>> slots = null;
        foreach (var method in type.Def.DeclaredMethods)
        {
            if (!method.RequiresClrOverride.OrDefault() && !method.ClrInterfaceImpls.HasValue && !method.ClrBaseImpls.HasValue)
                continue;
            var body = type.DeclaredMethods[method];
            _curMethodParams = _methodTypeParams.GetValueOrDefault(body);
            try
            {
                if (method.RequiresClrOverride.OrDefault())
                    Register(body, false, null, method.ClrOverrideRef.OrDefault()
                        ?? throw new InvalidOperationException($"ilemit: the override {body.Name} has no resolved member reference"));
                foreach (var impl in method.ClrInterfaceImpls.OrEmpty())
                    Register(body, true, impl, impl.MemberRef.OrDefault());
                foreach (var impl in method.ClrBaseImpls.OrEmpty())
                    Register(body, false, impl, impl.MemberRef.OrDefault());
            }
            finally { _curMethodParams = null; }
        }

        void Register(MethodBuilder body, bool isInterface, CirMethodImpl descriptor, MemberRefNode reference)
        {
            var role = isInterface ? "interface" : "base";
            if (body.IsStatic || !body.IsVirtual)
                throw new InvalidOperationException($"ilemit: {role} MethodImpl body '{body.Name}' is not a virtual instance method");
            if (descriptor != null && SelectedMethodArity(body, "a MethodImpl body") != descriptor.Arity)
                throw new InvalidOperationException($"ilemit: {role} MethodImpl descriptor arity does not match its body '{body.Name}'");
            MethodInfo definition;
            MethodInfo declaration;
            TypeNode.Fqn owner;
            DeclaredSignatureSlot[] parameters;
            DeclaredSignatureSlot result;
            if (reference != null)
            {
                if (descriptor != null && descriptor.LocalMethodDefinitionSlot.IsPresent)
                    throw new InvalidOperationException($"ilemit: {role} MethodImpl selects two declarations");
                if (reference.Kind != MemberRefNode.Kinds.Method || reference.DeclaringType is not TypeNode.Fqn selected
                    || descriptor != null && (reference.Name != descriptor.Member || reference.GenericArity != descriptor.Arity))
                    throw new InvalidOperationException($"ilemit: {role} MethodImpl disagrees with its selected reference: {reference.Describe()}");
                definition = (MethodInfo)ResolveMemberRef(reference);
                owner = selected with { Assembly = reference.Assembly };
                declaration = (MethodInfo)Sanction(AnchorOnUseSite(definition, reference));
                // The open reference was checked against the MethodDef. Close its exact CIR
                // signature, not reflection's lossy view of function pointers and modifiers.
                parameters = (reference.ParameterTypes ?? []).Select(Close).ToArray();
                result = Close(reference.ReturnType);
            }
            else
            {
                owner = descriptor.Owner as TypeNode.Fqn
                    ?? throw new InvalidOperationException($"ilemit: {role} MethodImpl owner must be an FQN");
                if (!descriptor.LocalMethodDefinitionSlot.HasValue && owner.DeclarationAssembly != null)
                    throw new InvalidOperationException($"ilemit: external MethodImpl '{owner.Name}.{descriptor.Member}' has no selected reference");
                if (!descriptor.LocalMethodDefinitionSlot.HasValue
                    || !_localMethodDefinitions.TryGetValue(descriptor.LocalMethodDefinitionSlot.Value, out var selected))
                    throw new InvalidOperationException($"ilemit: MethodImpl '{owner.Name}.{descriptor.Member}' has no selected local MethodDef");
                var method = selected.Declaration;
                if (!ReferenceEquals(EmittedMemberOwner(owner), selected.Owner)
                    || DeclaredMethodArity(method) != descriptor.Arity || PhysicalMethodName(method) != descriptor.Member
                    || (owner.Args?.Length ?? 0) != EffectiveTps(selected.Owner).Count
                    || !DescriptorTypeParamsMatch(descriptor, method, owner.Args))
                    throw new InvalidOperationException($"ilemit: MethodImpl '{owner.Name}.{descriptor.Member}' disagrees with its selected declaration");
                definition = selected.Builder;
                declaration = owner.Args is { Length: > 0 } ? AnchorMethod(InterfaceOwnerType(owner, out _), selected.Builder) : definition;
                parameters = method.Params.Select(parameter => Close(parameter.Type)).ToArray();
                result = Close(method.Ret);
            }
            DeclaredSignatureSlot Close(TypeNode t) => MapSignatureSlot(SubstTv(t, owner.Args));
            var arity = SelectedMethodArity(body, "a MethodImpl body");
            if (arity != SelectedMethodArity(definition, "a MethodImpl target"))
                throw new InvalidOperationException($"ilemit: MethodImpl body {type.TB.FullName}.{body.Name} declares generic arity {arity}, incompatible with {definition.Name}");
            if (definition.IsStatic || !definition.IsVirtual || definition.IsFinal || definition.DeclaringType.IsInterface != isInterface)
                throw new InvalidOperationException($"ilemit: invalid {role} MethodImpl target '{definition.Name}' on {owner.Name}");
            var closed = declaration.DeclaringType;
            var via = closed;
            if (descriptor != null)
            {
                if (descriptor.Owner is not TypeNode.Fqn stated)
                    throw new InvalidOperationException($"ilemit: {role} MethodImpl owner must be an FQN");
                via = InterfaceOwnerType(stated, out _);
                if (!MatchSlots(parameters, descriptor.Params.Select(MapSignatureSlot).ToArray()) || !MatchSlot(result, MapSignatureSlot(descriptor.Ret)))
                    throw new InvalidOperationException($"ilemit: {role} MethodImpl closed signature disagrees with {definition.Name} on {owner.Name}");
            }
            if (IsInterfaceType(via) != isInterface || !Reaches(type.TB, via, isInterface)
                || !SlotParamMatches(via, closed) && !Reaches(via, closed, isInterface))
                throw new InvalidOperationException($"ilemit: {role} MethodImpl owner '{owner.Name}' is not on the selected inheritance path of '{type.TB}'");

            var signature = Signature(body);
            if (!MatchSlots(parameters, signature.Parameters)
                || !MatchSlot(result, signature.Return) && (isInterface || !CovariantResult(signature.Return, result)))
                throw new InvalidOperationException($"ilemit: {role} MethodImpl body '{type.TB}.{body.Name}' does not match {owner.Name}.{definition.Name}");

            slots ??= new();
            var key = definition is MethodBuilder local ? (null, 0, local) : (definition.Module, definition.MetadataToken, (MethodBuilder)null);
            if (!slots.TryGetValue(key, out var applications)) slots[key] = applications = [];
            var prior = applications.FindIndex(application => SlotParamMatches(application.Owner, closed));
            if (prior >= 0)
            {
                if (ReferenceEquals(applications[prior].Body, body)) return;
                throw new InvalidOperationException($"ilemit: distinct bodies implement the same {role} MethodImpl {definition.Name} on '{type.TB}'");
            }
            applications.Add((closed, body));
            AuditExternal(declaration, "a MethodImpl target");
            _methodImpls.Add(new(type.TB, body, PersistableMethod(declaration), definition, owner.Args ?? []));
        }
    }

    bool CovariantResult(DeclaredSignatureSlot body, DeclaredSignatureSlot slot)
    {
        var from = body.Type;
        var to = slot.Type;
        if (!MatchSlot(body with { Type = to }, slot) || from.IsByRef || to.IsByRef
            || from.IsPointer || to.IsPointer || from.IsFunctionPointer || to.IsFunctionPointer
            || IsValueType(from) || IsValueType(to)) return false;
        return Reaches(from, to, IsInterfaceType(to));
    }

    // Follow only the physical parent and InterfaceImpl edges. Open builders cannot
    // enumerate their interfaces until bake, so retain the applications from pass 2.
    readonly Dictionary<TypeBuilder, List<Type>> _interfaceApplications = new();

    bool Reaches(Type start, Type target, bool interfaces)
    {
        var seen = new HashSet<Type>();
        return Visit(start);

        bool Visit(Type type)
        {
            var open = type.IsConstructedGenericType ? type.GetGenericTypeDefinition() : type;
            if (!seen.Add(open)) return false;
            try
            {
                var args = type.IsGenericType ? type.GetGenericArguments() : [];
                Type Apply(Type edge) => args.Length == 0 ? edge : SubstituteSignatureType(edge, open, args);
                if (interfaces)
                {
                    IEnumerable<Type> edges = open is TypeBuilder builder
                        ? _interfaceApplications.GetValueOrDefault(builder) ?? []
                        : open.GetInterfaces();
                    foreach (var edge in edges)
                    {
                        var applied = Apply(edge);
                        if (SlotParamMatches(applied, target) || open is TypeBuilder && Visit(applied)) return true;
                    }
                }
                if (open.BaseType is not { } parent) return false;
                var next = Apply(parent is SignatureShapeType ? parent.UnderlyingSystemType : parent);
                return SlotParamMatches(next, target) || Visit(next);
            }
            finally { seen.Remove(open); }
        }
    }

    // Re-mapping a generic modifier can allocate another TypeBuilderInstantiation for the same slot.
    bool MatchModifiers(Type[] left, Type[] right) => left.Length == right.Length
        && left.Zip(right, SlotParamMatches).All(equal => equal);
    bool MatchSlot(DeclaredSignatureSlot left, DeclaredSignatureSlot right) => SlotParamMatches(left.Type, right.Type)
        && MatchModifiers(left.Required, right.Required) && MatchModifiers(left.Optional, right.Optional)
        && (left.ModifierOrder ?? []).SequenceEqual(right.ModifierOrder ?? []);
    bool MatchSlots(DeclaredSignatureSlot[] left, DeclaredSignatureSlot[] right) => left.Length == right.Length
        && left.Zip(right, MatchSlot).All(equal => equal);
}
