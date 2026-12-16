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
                    Register(method, body, false, null, method.ClrOverrideRef.OrDefault()
                        ?? throw new InvalidOperationException($"ilemit: the override {body.Name} has no resolved member reference"));
                foreach (var impl in method.ClrInterfaceImpls.OrEmpty())
                    Register(method, body, true, impl, impl.MemberRef.OrDefault());
                foreach (var impl in method.ClrBaseImpls.OrEmpty())
                    Register(method, body, false, impl, impl.MemberRef.OrDefault());
            }
            finally { _curMethodParams = null; }
        }

        void Register(CirMethod source, MethodBuilder body, bool isInterface, CirMethodImpl descriptor, MemberRefNode reference)
        {
            var role = isInterface ? "interface" : "base";
            if (body.IsStatic || !body.IsVirtual || type.IsInterface && !body.IsFinal)
                throw new InvalidOperationException($"ilemit: {role} MethodImpl body '{body.Name}' is not a virtual instance method");
            if (descriptor != null && SelectedMethodArity(body, "a MethodImpl body") != descriptor.Arity)
                throw new InvalidOperationException($"ilemit: {role} MethodImpl descriptor arity does not match its body '{body.Name}'");
            MethodInfo definition;
            MethodInfo declaration;
            TypeNode.Fqn owner;
            TypeNode[] parameters;
            TypeNode result;
            if (reference != null)
            {
                if (descriptor != null && descriptor.LocalMethodDefinitionSlot.IsPresent)
                    throw new InvalidOperationException($"ilemit: {role} MethodImpl selects two declarations");
                // member-lookup-residual: check the descriptor against its selected MemberRef; no candidate search.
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
            TypeNode Close(TypeNode t) => SubstTv(t, owner.Args);
            var arity = SelectedMethodArity(body, "a MethodImpl body");
            if (arity != SelectedMethodArity(definition, "a MethodImpl target"))
                throw new InvalidOperationException($"ilemit: MethodImpl body {type.TB.FullName}.{body.Name} declares generic arity {arity}, incompatible with {definition.Name}");
            if (definition.IsStatic || !definition.IsVirtual || definition.IsFinal || definition.DeclaringType.IsInterface != isInterface
                || (definition.CallingConvention & CallingConventions.VarArgs) != 0)
                throw new InvalidOperationException($"ilemit: invalid {role} MethodImpl target '{definition.Name}' on {owner.Name}");
            var closed = declaration.DeclaringType;
            if (arity != 0)
            {
                var formals = definition is MethodBuilder builder
                    ? _methodTypeParams[builder] : definition.GetGenericArguments();
                var arguments = _methodTypeParams[body];
                for (int i = 0; i < arity; i++)
                    if (!PermitsSlot(formals[i], arguments[i], closed, formals, arguments))
                        throw new InvalidOperationException($"ilemit: MethodImpl body '{body.Name}' has stronger constraints on !!{i} than {definition.Name}");
            }
            var via = closed;
            if (descriptor != null)
            {
                if (descriptor.Owner is not TypeNode.Fqn stated)
                    throw new InvalidOperationException($"ilemit: {role} MethodImpl owner must be an FQN");
                via = InterfaceOwnerType(stated, out _);
                if (!MatchSlots(parameters, descriptor.Params) || !MatchSlot(result, descriptor.Ret))
                    throw new InvalidOperationException($"ilemit: {role} MethodImpl closed signature disagrees with {definition.Name} on {owner.Name}");
            }
            if (IsInterfaceType(via) != isInterface || !Reaches(type.TB, via, isInterface)
                || !SlotParamMatches(via, closed) && (isInterface || !Reaches(via, closed, false)))
                throw new InvalidOperationException($"ilemit: {role} MethodImpl owner '{owner.Name}' is not on the selected inheritance path of '{type.TB}'");

            if (!MatchSlots(parameters, source.Params.Select(p => p.Type))
                || !MatchSlot(result, source.Ret) && (isInterface || !CovariantResult(source.Ret, result)))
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

    readonly Dictionary<Type, GenericParameterAttributes> _parameterFlags = new();
    readonly Dictionary<Type, Type[]> _parameterBounds = new();

    GenericParameterAttributes Flags(Type parameter) => parameter is GenericTypeParameterBuilder
        ? _parameterFlags.GetValueOrDefault(parameter) : parameter.GenericParameterAttributes;
    Type[] Bounds(Type parameter) => parameter is GenericTypeParameterBuilder
        ? _parameterBounds.GetValueOrDefault(parameter) ?? [] : parameter.GetGenericParameterConstraints();

    bool PermitsSlot(Type formal, Type body, Type owner, Type[] formals, Type[] arguments)
    {
        var offered = Flags(formal);
        var required = Flags(body);
        if (offered.HasFlag(GenericParameterAttributes.NotNullableValueTypeConstraint))
            offered |= GenericParameterAttributes.DefaultConstructorConstraint;
        if (IsReference(formal)) offered |= GenericParameterAttributes.ReferenceTypeConstraint;
        if ((required & GenericParameterAttributes.SpecialConstraintMask & ~offered) != 0
            || offered.HasFlag(GenericParameterAttributes.AllowByRefLike) && !required.HasFlag(GenericParameterAttributes.AllowByRefLike))
            return false;
        foreach (var bound in Bounds(body))
        {
            if (bound == Bcl("System.Object") || bound == Bcl("System.ValueType")
                && offered.HasFlag(GenericParameterAttributes.NotNullableValueTypeConstraint)) continue;
            var candidates = Bounds(formal).Select(t => SubstituteSignatureType(t, formal.DeclaringType,
                owner.IsGenericType ? owner.GetGenericArguments() : [], formals, arguments));
            if (!candidates.Any(t => SlotParamMatches(t, bound) || ReferenceConversion(t, bound))) return false;
        }
        return true;
    }

    bool CovariantResult(TypeNode body, TypeNode slot)
    {
        // A new result can narrow the reference type, not change modifiers or
        // the calling convention. The selected slot is never inferred from it.
        while (body is TypeNode.Mod actual && slot is TypeNode.Mod expected
            && actual.Req == expected.Req && MatchSlot(actual.M, expected.M))
            (body, slot) = (actual.Of, expected.Of);
        return body is not TypeNode.Mod && slot is not TypeNode.Mod
            && ReferenceConversion(MapType(body), MapType(slot));
    }

    bool IsReference(Type type) => type.IsGenericParameter
        ? Flags(type).HasFlag(GenericParameterAttributes.ReferenceTypeConstraint)
            || Bounds(type).Any(t => !t.IsGenericParameter && !IsInterfaceType(t) && t != Bcl("System.Object")
                && t != Bcl("System.ValueType") && t != Bcl("System.Enum") && !IsValueType(t))
        : !type.IsPointer && !type.IsByRef && !type.IsFunctionPointer && !IsValueType(type);

    bool ReferenceConversion(Type from, Type to)
    {
        if (!IsReference(from) || !IsReference(to)) return false;
        if (to == Bcl("System.Object")) return true;
        if (from.IsGenericParameter) return Bounds(from).Any(bound => SlotParamMatches(bound, to) || ReferenceConversion(bound, to));
        if (to.IsGenericParameter) return false;
        if (to.IsArray) return from.IsArray && from.IsSZArray == to.IsSZArray && from.GetArrayRank() == to.GetArrayRank()
            && ReferenceConversion(from.GetElementType(), to.GetElementType());
        return VariantApplication(from, to) || Reaches(from, to, IsInterfaceType(to), allowVariance: true);
    }

    bool VariantApplication(Type from, Type to)
    {
        if (!from.IsConstructedGenericType || !to.IsConstructedGenericType
            || from.GetGenericTypeDefinition() != to.GetGenericTypeDefinition()) return false;
        var formals = from.GetGenericTypeDefinition().GetGenericArguments();
        var actual = from.GetGenericArguments();
        var expected = to.GetGenericArguments();
        for (var i = 0; i < formals.Length; i++)
        {
            if (SlotParamMatches(actual[i], expected[i])) continue;
            var variance = Flags(formals[i]) & GenericParameterAttributes.VarianceMask;
            if (variance == GenericParameterAttributes.Covariant && ReferenceConversion(actual[i], expected[i])) continue;
            if (variance == GenericParameterAttributes.Contravariant && ReferenceConversion(expected[i], actual[i])) continue;
            return false;
        }
        return true;
    }

    // Follow only the physical parent and InterfaceImpl edges. Open builders cannot
    // enumerate their interfaces until bake, so retain the applications from pass 2.
    readonly Dictionary<TypeBuilder, List<Type>> _interfaceApplications = new();

    bool Reaches(Type start, Type target, bool interfaces, bool allowVariance = false)
    {
        bool Matches(Type application) => SlotParamMatches(application, target)
            || allowVariance && VariantApplication(application, target);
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
                        // A metadata-backed Type can expose only its declared interface edges.
                        // Carry the applied arguments through every edge, including imported ones.
                        if (Matches(applied) || Visit(applied)) return true;
                    }
                }
                if (open.BaseType is not { } parent) return false;
                var next = Apply(parent is SignatureShapeType ? parent.UnderlyingSystemType : parent);
                return Matches(next) || Visit(next);
            }
            finally { seen.Remove(open); }
        }
    }

    // Re-mapping a generic modifier can allocate another TypeBuilderInstantiation for the same slot.
    bool MatchModifiers(Type[] left, Type[] right) => left.Length == right.Length
        && left.Zip(right, SlotParamMatches).All(equal => equal);
    // Reflection loses interior modifiers and explicit array bounds. Use the
    // same full signature identity as MethodDef allocation before mapping types.
    bool MatchSlot(TypeNode left, TypeNode right) => DefinitionSigCanon(left) == DefinitionSigCanon(right);
    bool MatchSlots(IEnumerable<TypeNode> left, IEnumerable<TypeNode> right) =>
        left.Select(DefinitionSigCanon).SequenceEqual(right.Select(DefinitionSigCanon));
}
