// AUTO-SPLIT from Program.cs — part of the `Emitter` partial class (see Program.cs for the overview).
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using DotKt.Cir;

// Member resolution: fields/methods/ctors against TypeBuilders + reflected BCL, sig-key matching, type lookup.
sealed partial class Emitter
{
    // Local member descriptors can link only against actual emitted definitions.
    TypeInfo EmittedMemberOwner(DotKt.Bir.TypeNode.Fqn owner) => owner switch
    {
        { DeclarationAssembly: null } => _types.GetValueOrDefault(owner.Name),
        { Assembly: not null } => SelfScopedDefinition(owner),
        _ => null,
    };

    FieldInfo LinkLocalField(DotKt.Bir.TypeNode owner, string name, int slot, bool? isStatic, out Type fieldType, string position)
    {
        if (!_localFieldDefinitions.TryGetValue(slot, out var selected))
            throw new InvalidOperationException(
                $"ilemit: {position} refers to unknown local FieldDef slot {slot}");
        if (owner is not DotKt.Bir.TypeNode.Fqn application
            || !ReferenceEquals(EmittedMemberOwner(application), selected.Owner)
            || (application.Args?.Length ?? 0) != EffectiveTps(selected.Owner).Count)
            throw new InvalidOperationException(
                $"ilemit: {position} '{name}' does not match the declaring application of local FieldDef slot {slot}");
        var field = selected.Builder;
        if (isStatic.HasValue && field.IsStatic != isStatic.Value)
            throw new InvalidOperationException($"ilemit: {position} does not match its selected FieldDef's staticness");
        fieldType = field.FieldType;
        if (application.Args is not { Length: > 0 } arguments) return field;
        var mapped = arguments.Select(argument => RequireGenericArgument(MapType(argument), argument)).ToArray();
        fieldType = SubstituteSignatureType(fieldType, selected.Owner.TB, mapped);
        return AnchorField(ConstructedType(selected.Owner.TB, mapped), field);
    }

    // A BCL constructed generic (List<T>, HashSet<T>, Dictionary<K,V>) whose type argument is an EMITTED type
    // (a TypeBuilderInstantiation) refuses reflection — `GetConstructor`/`GetMethod` throw "does not support
    // resolving members" (feedback item 12). Re-anchor the OPEN definition's member onto the constructed type via
    // the static TypeBuilder.GetX helpers, like the local field and method linkers for emitted generics.
    static bool IsTbInstantiation(Type t) =>
        t.IsGenericType && !t.IsGenericTypeDefinition &&
        // The type's own open definition is a TypeBuilder (`Iterator<int>` while Iterator is being emitted), OR one of
        // its args transitively involves a TypeBuilder. The first clause is what `ContainsTypeBuilder` also needed: a
        // constructed-generic-of-a-TypeBuilder is itself a TypeBuilderInstantiation but is not `is TypeBuilder`.
        (t.GetGenericTypeDefinition() is TypeBuilder || t.GetGenericArguments().Any(IsBuilderTypeArgument));

    // The ARGUMENT half of the rule above, on its own: a type argument that drags this module's own builders into an
    // instantiation. Asking it of an argument directly answers, for a definition that is NOT a TypeBuilder (every BCL
    // generic), exactly what IsTbInstantiation answers of the instantiation — without constructing that instantiation
    // to ask. Shared rather than restated so the two cannot drift apart.
    static bool IsBuilderTypeArgument(Type t) =>
        t is TypeBuilder or GenericTypeParameterBuilder || (t.IsGenericType && IsTbInstantiation(t));

    // True when `t` is (or transitively contains) a generic PARAMETER — a GenericTypeParameterBuilder of the enclosing
    // emitting context. Distinguishes a concrete owner instantiation (`Holder<int>`) from an erased-context one
    // (`Holder<E>` referenced from inside another generic). Recursive, NOT Type.ContainsGenericParameters (unreliable
    // on un-baked builder instantiations); GenericTypeParameterBuilder reports IsGenericParameter reliably.
    static bool ContainsGenericParam(Type t) =>
        t.IsGenericParameter || (t.IsGenericType && t.GetGenericArguments().Any(ContainsGenericParam))
        || t.HasElementType && ContainsGenericParam(t.GetElementType())
        || t.IsFunctionPointer && (ContainsGenericParam(t.GetFunctionPointerReturnType())
            || t.GetFunctionPointerParameterTypes().Any(ContainsGenericParam));

    // Substitute an open TYPE's own generic parameters (positionally = `typeArgs`) throughout a member reference as
    // declared on that open def — including CONSTRUCTED args (`ICollection<KeyValuePair<K,V>>` with
    // K:=string,V:=int -> `ICollection<KeyValuePair<string,int>>`). Re-anchoring is onto the OWNER's instantiation and
    // nothing else, so only an owner-declared parameter is a position in `typeArgs`.
    // A METHOD's own type parameters are `IsGenericParameter` too (`DeclaringMethod != null`) and number from zero in
    // their OWN scope, so substituting them positionally would rewrite `<U, V> put(x: T, u: U, v: V)`'s `U` with the
    // owner's first type argument and index past the end at `V`. They are already correct against the method being
    // matched — the method is still open there — so they are returned unchanged.
    // An ELEMENT-wrapped position (`T[]`, `T&`, `T*`, and their nesting) is neither a generic parameter nor a generic
    // type, so it used to fall through as the OPEN `T[]` — a signature the instantiation never has. It is rebuilt
    // structurally here, exactly as `SubstituteMethodArgs` does on the method axis.
    static Type SubstituteIfaceArgs(Type t, Type[] typeArgs)
    {
        if (t.IsGenericParameter) return t.DeclaringMethod == null ? typeArgs[t.GenericParameterPosition] : t;
        if (t.IsFunctionPointer) return RemapFunctionPointer(t, child => SubstituteIfaceArgs(child, typeArgs));
        if (t.HasElementType)
        {
            var e = SubstituteIfaceArgs(t.GetElementType(), typeArgs);
            if (ReferenceEquals(e, t.GetElementType())) return t;
            return RebuildSignatureElement(t, e);
        }
        if (!t.IsGenericType) return t;
        var args = t.GetGenericArguments().Select(a => SubstituteIfaceArgs(a, typeArgs)).ToArray();
        return ConstructedType(t.GetGenericTypeDefinition(), args);
    }

    // Recursively replace the generic-parameter references in `from` (a method's OPEN type params) with the concrete
    // `to` (its call-site type args), reaching NESTED positions (a `Func<T,R>` param -> `Func<Res,int>`). Matches by
    // reference identity (reliable for a reflected method's own params) AND by method-scoped position (a
    // MethodBuilderInstantiation may hand back normalized param objects that are not reference-equal). Element/generic
    // structure is rebuilt; a non-generic leaf and a TYPE-scoped param are returned unchanged.
    static Type SubstituteMethodArgs(Type t, Type[] from, Type[] to)
    {
        for (int i = 0; i < from.Length && i < to.Length; i++) if (ReferenceEquals(t, from[i])) return to[i];
        if (t.IsGenericParameter)
            return t.DeclaringMethod != null && t.GenericParameterPosition < to.Length ? to[t.GenericParameterPosition] : t;
        if (t.IsFunctionPointer) return RemapFunctionPointer(t, child => SubstituteMethodArgs(child, from, to));
        if (t.HasElementType)
        {
            var e = SubstituteMethodArgs(t.GetElementType(), from, to);
            if (ReferenceEquals(e, t.GetElementType())) return t;
            return RebuildSignatureElement(t, e);
        }
        var ga = t.GetGenericArguments();
        if (ga.Length == 0) return t;
        var subd = ga.Select(a => SubstituteMethodArgs(a, from, to)).ToArray();
        return subd.SequenceEqual(ga) ? t : ConstructedType(t.GetGenericTypeDefinition(), subd);
    }

    // Structural substitution for the combined owner-type + method-type parameter map used while materializing a
    // MethodSpec from an already-bound CIR owner. This is bookkeeping for argument/return emission only; member and
    // overload selection have already been completed by bir2cir.
    static Type SubstituteTypeMap(Type t, IReadOnlyDictionary<Type, Type> map)
    {
        if (t == null) return null;
        if (map.TryGetValue(t, out var direct)) return direct;
        if (t.IsFunctionPointer) return RemapFunctionPointer(t, child => SubstituteTypeMap(child, map));
        if (t.HasElementType)
        {
            var elem = SubstituteTypeMap(t.GetElementType(), map);
            if (ReferenceEquals(elem, t.GetElementType())) return t;
            return RebuildSignatureElement(t, elem);
        }
        var args = t.GetGenericArguments();
        if (args.Length == 0) return t;
        var subst = args.Select(a => SubstituteTypeMap(a, map)).ToArray();
        return subst.SequenceEqual(args) ? t : ConstructedType(t.GetGenericTypeDefinition(), subst);
    }

    // Exact physical type comparison for interface/base-slot wiring. TypeBuilderInstantiation objects are not
    // reference-equal even when they denote the same constructed type, so compare their generic definitions and
    // arguments recursively. This must remain discriminating below the top level: CLR property/indexer accessors may
    // overload on `IList<string>` vs `IList<int>`, and a shallow `Name` comparison would wire the wrong MethodImpl.
    // A METHOD's own type parameter is the one thing here with NO name identity across two declarations: the CLI
    // encodes it as `!!i` (ECMA-335 II.23.2.12) and an override may rename it — `<X, Y> keep(x, u, v)` fills
    // `<U, V> keep(...)`, same slot, different spelling. So two method-scoped parameters are the same position when
    // their indices agree, and the name comparison is never asked about them.
    bool SlotParamMatches(Type body, Type iface)
    {
        if (ReferenceEquals(body, iface) || body == iface) return true;
        if (body == null || iface == null) return false;
        if (body.IsGenericParameter || iface.IsGenericParameter)
        {
            if (!body.IsGenericParameter || !iface.IsGenericParameter) return false;
            var bodyMethod = IsMethodScoped(body);
            var ifaceMethod = IsMethodScoped(iface);
            return bodyMethod == ifaceMethod
                   && body.GenericParameterPosition == iface.GenericParameterPosition;
        }
        if (body.HasElementType || iface.HasElementType)
        {
            if (body.IsArray != iface.IsArray || body.IsByRef != iface.IsByRef || body.IsPointer != iface.IsPointer)
                return false;
            if (body.IsArray && (body.GetArrayRank() != iface.GetArrayRank() || body.IsSZArray != iface.IsSZArray)) return false;
            return SlotParamMatches(body.GetElementType(), iface.GetElementType());
        }
        if (body.IsFunctionPointer || iface.IsFunctionPointer)
        {
            if (!body.IsFunctionPointer || !iface.IsFunctionPointer || body.IsUnmanagedFunctionPointer != iface.IsUnmanagedFunctionPointer
                || !body.GetFunctionPointerCallingConventions().SequenceEqual(iface.GetFunctionPointerCallingConventions())) return false;
            var left = body.GetFunctionPointerParameterTypes();
            var right = iface.GetFunctionPointerParameterTypes();
            return left.Length == right.Length && left.Zip(right, SlotParamMatches).All(equal => equal)
                && SlotParamMatches(body.GetFunctionPointerReturnType(), iface.GetFunctionPointerReturnType());
        }
        if (body.IsGenericType || iface.IsGenericType)
        {
            if (!body.IsGenericType || !iface.IsGenericType) return false;
            Type bodyDef;
            Type ifaceDef;
            try
            {
                bodyDef = body.IsGenericTypeDefinition ? body : body.GetGenericTypeDefinition();
                ifaceDef = iface.IsGenericTypeDefinition ? iface : iface.GetGenericTypeDefinition();
            }
            catch { return false; }
            if (bodyDef != ifaceDef) return false;
            var bodyArgs = body.GetGenericArguments();
            var ifaceArgs = iface.GetGenericArguments();
            return bodyArgs.Length == ifaceArgs.Length
                   && bodyArgs.Zip(ifaceArgs, SlotParamMatches).All(match => match);
        }
        return false;
    }

    // Whose scope a generic parameter belongs to. A REFLECTED declaration answers directly; an EMITTED
    // `GenericTypeParameterBuilder` reports neither a declaring method nor a declaring type (measured — both are null
    // for a type's parameter AND for a method's), so `_emittedMethodTps` is the only thing that can tell them apart.
    bool IsMethodScoped(Type t) =>
        t.IsGenericParameter && (t.DeclaringMethod != null || _emittedMethodTps.Contains(t));

    static bool DescriptorTypeParamsMatch(CirMethodImpl descriptor, CirMethod declaration,
        DotKt.Bir.TypeNode[] ownerArgs = null)
    {
        if (!descriptor.TypeParams.IsPresent) return true;
        if (!declaration.TypeParams.IsPresent) return descriptor.TypeParams.HasValue && descriptor.TypeParams.Value.Length == 0;
        if (!descriptor.TypeParams.HasValue || !declaration.TypeParams.HasValue
            || descriptor.TypeParams.Value.Length != declaration.TypeParams.Value.Length) return false;
        var describedParams = descriptor.TypeParams.Value;
        var declaredParams = declaration.TypeParams.Value;
        for (var i = 0; i < describedParams.Length; i++)
        {
            if (!TypeParameterSpecialConstraints(describedParams[i])
                    .SetEquals(TypeParameterSpecialConstraints(declaredParams[i])))
                return false;
            var describedConstraints = TypeParameterConstraints(describedParams[i]).ToList();
            var declaredConstraints = TypeParameterConstraints(declaredParams[i])
                .Select(constraint => SubstTv(constraint, ownerArgs)).ToList();
            if (describedConstraints.Count != declaredConstraints.Count) return false;
            foreach (var constraint in describedConstraints)
            {
                var match = declaredConstraints.FindIndex(candidate => candidate.Equals(constraint));
                if (match < 0) return false;
                declaredConstraints.RemoveAt(match);
            }
        }
        return true;
    }

    static IEnumerable<DotKt.Bir.TypeNode> TypeParameterConstraints(CirTypeParameter parameter) => parameter.Constraints.OrEmpty();

    static HashSet<string> TypeParameterSpecialConstraints(CirTypeParameter parameter)
        => parameter.SpecialConstraints.OrEmpty().ToHashSet(StringComparer.Ordinal);


    // The generic arity of the method DEFINITION a CIR operand selected. A local MethodBuilder answers from the
    // parameters it was declared with (its own IsGenericMethodDefinition is not answerable before bake); a member
    // anchored on a constructed owner answers from the open definition it was anchored from. An operand that is
    // already a constructed MethodSpec is not a definition: CIR states the instantiation, so arriving instantiated
    // means some earlier step applied arguments this node does not carry.
    int SelectedMethodArity(MethodInfo method, string operation)
    {
        var definition = _anchoredMethodDefinitions.GetValueOrDefault(method, method);
        if (definition is MethodBuilder builder)
            return _methodTypeParams.TryGetValue(builder, out var parameters) ? parameters.Length : 0;
        if (definition.IsGenericMethod && !definition.IsGenericMethodDefinition)
            throw new InvalidOperationException(
                $"ilemit: {operation} selects the already-instantiated method {definition.DeclaringType}.{definition.Name}; "
                + "a CIR operand names a method definition and carries its own type arguments");
        return definition.IsGenericMethodDefinition ? definition.GetGenericArguments().Length : 0;
    }

    // A CIR operand's method type-argument count is the selected definition's generic arity — exactly, in both
    // directions. Extra arguments on a non-generic definition and a generic definition without its arguments are
    // the same defect: the operand does not describe the declaration it names.
    void RequireMethodArity(MethodInfo method, int typeArgumentCount, string operation)
    {
        var arity = SelectedMethodArity(method, operation);
        if (arity != typeArgumentCount)
            throw new InvalidOperationException(
                $"ilemit: {operation} carries {typeArgumentCount} method type argument(s) for "
                + $"{method.DeclaringType}.{method.Name}, whose definition declares {arity}");
    }

    // The selected definition instantiated with exactly the operand's own method type arguments.
    MethodInfo InstantiateSelected(MethodInfo method, IReadOnlyList<DotKt.Bir.TypeNode> typeArguments, string operation)
    {
        RequireMethodArity(method, typeArguments.Count, operation);
        return typeArguments.Count == 0 ? method : ConstructedMethod(method, typeArguments.Select(MapType).ToArray());
    }

    MethodInfo ApplyTypeArgs(MethodInfo m, DotKt.Bir.TypeNode[] typeArguments, out Type retType, out Type[] paramTypes)
    {
        if (m == null) throw new NotSupportedException("unresolved method");
        RequireMethodArity(m, typeArguments.Length, "a call");
        var ps = _mparams.TryGetValue(m, out var p) ? p : null;
        if (typeArguments.Length > 0)
        {
            var targs = typeArguments.Select(MapType).ToArray();
            if (m is SignatureMethod signature && signature.IsGenericMethodDefinition)
            {
                // The signature view retains open declaration types for metadata serialization.
                // Stack typing uses that same CIR-selected member with both owner and method arguments applied.
                var constructed = ConstructedMethod(signature, targs);
                retType = ReturnTypeOf(constructed);
                paramTypes = ParametersOf(constructed).Select(parameter => parameter.ParameterType).ToArray();
                return constructed;
            }
            // Substitute by REFERENCE IDENTITY (the method's own gp builders -> the concrete type args), NOT by
            // reflecting `DeclaringMethod`/`GenericParameterPosition` — those are null/garbage on an un-baked
            // MethodBuilder, which silently dropped the substitution and boxed value args. Identity is reliable.
            var sub = new Dictionary<Type, Type>();
            if (m is MethodBuilder mbk && _methodTypeParams.TryGetValue(mbk, out var gps))
            {
                int k = 0;
                foreach (var gp in gps) sub[gp] = targs[k++];
            }
            // A generic method on a CONSTRUCTED-generic TypeBuilder owner must keep BOTH instantiations from CIR:
            // owner `Base<X>` and method `<Y>`. TypeBuilder.GetMethod has already anchored `m` to that owner; applying
            // the method args to the anchored method is the mechanical MethodSpec construction. Falling back to the
            // OPEN MethodBuilder loses `Base<X>` and creates an invalid MemberRef whenever X is an enclosing method/type
            // parameter ("containing type is not fully instantiated").
            if (m is not MethodBuilder
                && _anchoredMethodDefinitions.TryGetValue(m, out var openDefinition)
                && openDefinition is MethodBuilder openMb
                && openMb.DeclaringType is TypeBuilder openTb
                && m.DeclaringType is Type constructedOwner)
            {
                // AnchorMethod recorded the exact open declaration selected from CIR's complete local signature.
                // Keep using that MethodDef here: looking it up again by name + generic arity can select a sibling
                // overload and substitute the wrong parameter/return types even though `m` itself is the right token.
                if (_methodTypeParams.TryGetValue(openMb, out var ogps))
                {
                    int k = 0;
                    foreach (var gp in ogps) sub[gp] = targs[k++];
                    var cpars = openTb.GetGenericArguments();
                    var cargs = constructedOwner.GetGenericArguments();
                    for (int i = 0; i < cpars.Length && i < cargs.Length; i++) sub[cpars[i]] = cargs[i];
                    retType = SubstituteTypeMap(openMb.ReturnType, sub);
                    paramTypes = _mparams.TryGetValue(openMb, out var ops)
                        ? ops.Select(x => SubstituteTypeMap(x, sub)).ToArray() : ps;
                    return ConstructedMethod(m, targs);
                }
            }
            retType = sub.TryGetValue(m.ReturnType, out var r) ? r : m.ReturnType;
            paramTypes = ps?.Select(x => sub.TryGetValue(x, out var s) ? s : x).ToArray();
            var inst = ConstructedMethod(m, targs);
            // A pure-reflection generic method carries no `_mparams`/`_methodTypeParams` record, so `sub` is empty and
            // `ps` is null — read the concrete signature straight off the instantiation instead, so the
            // return type and value-arg boxing decisions are correct. Gated to reflection instantiations whose owner is
            // NOT a TypeBuilder instantiation (those go through the branches above / can't be reflected pre-bake).
            // ps==null => a REFERENCED method (an emitted MethodBuilder records its params in _mparams). Read the
            // concrete signature straight off the instantiation so paramTypes isn't left NULL — a null paramTypes makes
            // EmitArgsTyped emit each arg RAW (no target), so a lambda arg to a stdlib method's DELEGATE parameter
            // (e.g. MapsKt.mapValues's `(Map.Entry)->R`) is self-built from its own `funcType` and never rewrapped into
            // the callee's declared delegate type -> ilverify StackUnexpected wherever the two instantiations differ.
            // Covers a generic static on a NON-generic file class (MapsKt) too — the
            // prior `DeclaringType.IsGenericType` guard only caught external-generic owners (Result`1). Excludes a
            // MethodBuilderInstantiation owner (GetParameters throws pre-bake), which never reaches here (ps!=null).
            if (ps == null && inst is not MethodBuilder
                && (inst.DeclaringType is not { IsGenericType: true } idt || !IsTbInstantiation(idt)))
            {
                // When `inst` is a MethodBuilderInstantiation (an external generic method instantiated over a
                // TypeBuilder arg — `AutoCloseableKt.use<Res,R>`, Res a user class being emitted), its GetParameters()/
                // ReturnType come back with the method's type params UNSUBSTITUTED (open `Func<T,R>`). Substitute them
                // to the concrete `targs` so a nested delegate param (`Func<T,R>` -> `Func<Res,int>`) is a rewrap
                // target — else the block arg is emitted against the OPEN param and self-built into a delegate that
                // does not match the callee's (ilverify StackUnexpected). A runtime instantiation already yields
                // concrete members -> no-op.
                // Substitute over the OPEN reflected method `m` — its param generic-params ARE reference-equal to
                // `m.GetGenericArguments()`, so SubstituteMethodArgs matches them reliably. `inst.GetParameters()` may
                // hand back normalized param objects with a null DeclaringMethod, defeating the positional fallback.
                var openGps = m.GetGenericArguments();
                retType = SubstituteMethodArgs(m.ReturnType, openGps, targs);
                paramTypes = m.GetParameters().Select(p => SubstituteMethodArgs(p.ParameterType, openGps, targs)).ToArray();
            }
            return inst;
        }
        retType = m.ReturnType;
        paramTypes = ps;
        return m;
    }

    // A MethodDef's signature retains exact generic-parameter scope and position.
    MethodSigKey DefinitionSigKey(string name, CirMethod methodDef) =>
        DefinitionSigKey(name, DeclaredMethodArity(methodDef),
            methodDef.Params.Select(p => p.Type), methodDef.Ret);

    MethodSigKey DefinitionSigKey(string name, int methodArity, IEnumerable<DotKt.Bir.TypeNode> sig,
        DotKt.Bir.TypeNode returnType = null) =>
        new(name, methodArity, string.Join("|", sig.Select(DefinitionSigCanon)),
            returnType == null ? null : DefinitionSigCanon(returnType));

    static int DeclaredMethodArity(CirMethod methodDef) => methodDef.TypeParams.OrEmpty().Length;

    static string PhysicalMethodName(CirMethod methodDef) => methodDef.Name;

    static DotKt.Bir.TypeNode[] MethodTypeArguments(DotKt.Cir.OptionalField<DotKt.Bir.TypeNode[]> arguments)
        => arguments.IsPresent ? arguments.Value : [];

    string DefinitionSigCanon(DotKt.Bir.TypeNode t) => DefinitionSigCanon(t, SignatureTypeDefinition);

    string DefinitionSigCanon(DotKt.Bir.TypeNode t, Func<DotKt.Bir.TypeNode.Fqn, Type> resolve)
    {
        string Canon(DotKt.Bir.TypeNode node) => node switch
        {
            DotKt.Bir.TypeNode.Mod m => (m.Req ? "modreq:" : "modopt:") + Canon(m.M) + ":" + Canon(m.Of),
            DotKt.Bir.TypeNode.Fqn f => NominalDefinitionSignature(resolve(f), f.Args, Canon),
            DotKt.Bir.TypeNode.Tv tv => "gp:" + tv.Scope + ":" + tv.I,
            DotKt.Bir.TypeNode.Fn => throw new InvalidOperationException("CIR delegate slot is not nominal"),
            DotKt.Bir.TypeNode.FnPtr pointer => FunctionPointerKey(pointer, Canon),
            DotKt.Bir.TypeNode.Ptr pointer => "ptr:" + Canon(pointer.Of),
            DotKt.Bir.TypeNode.Nullable n => (n.Of is DotKt.Bir.TypeNode.Fqn named ? IsValueType(resolve(named)) : IsSignatureValueType(n.Of))
                ? NominalDefinitionSignature(Bcl("System.Nullable`1"), [n.Of], Canon)
                : Canon(n.Of),
            DotKt.Bir.TypeNode.Oblivious o => Canon(o.Of),
            DotKt.Bir.TypeNode.Array a => "array:" + a.Rank + ":" + a.SzArray + ":"
                + string.Join(",", a.Sizes ?? []) + ":" + string.Join(",", a.LowerBounds ?? []) + ":" + Canon(a.Elem),
            DotKt.Bir.TypeNode.ByRef b => "byref:" + Canon(b.Of),
            _ => "object",
        };
        return Canon(t);
    }

    // Resolve only the nominal leaves, by the same TypeDef mapping used to
    // emit the signature. Open variables belong to the encoded frame, not a
    // Reflection.Emit builder; no overload lookup is performed here.
    Type SignatureTypeDefinition(DotKt.Bir.TypeNode.Fqn type) =>
        type.Assembly != null || type.Args == null ? MapType(type with { Args = null })
            : GenericDefinition(type.Name, type.Args.Length);

    static string NominalDefinitionSignature(Type definition, DotKt.Bir.TypeNode[] arguments, Func<DotKt.Bir.TypeNode, string> encode)
    {
        static string Part(string value) => $"{value.Length}:{value}";
        var identity = "def:" + Part(definition.Assembly.FullName) + Part(definition.FullName);
        return arguments is { Length: > 0 }
            ? identity + "[" + string.Join(",", arguments.Select(encode)) + "]" : identity;
    }


    static string FunctionPointerKey(DotKt.Bir.TypeNode.FnPtr signature, Func<DotKt.Bir.TypeNode, string> encode) =>
        "fnPtr:" + signature.CallingConvention + ":" + signature.GenericArity + ":" + signature.RequiredParams
        + "[" + string.Join(";", signature.Params.Select(encode)) + "]->" + encode(signature.Ret);

    // Signature indexing precedes creation of the MethodDef's generic-parameter builders. A constructed
    // type's value/reference classification belongs to its TypeDef, independent of its arguments. Resolve
    // that definition without trying to instantiate method variables in a frame that does not exist yet.
    bool IsSignatureValueType(DotKt.Bir.TypeNode type) => type is DotKt.Bir.TypeNode.Fqn f
        ? IsValueType(SignatureTypeDefinition(f))
        : IsValueType(MapType(type));

    // Substitute a type-scope type variable `Tv{type,i}` -> `args[i]` (the interface's instantiation), recursively.
    // Used to re-anchor an interface method's declared type (which names the INTERFACE's own params) to the
    // implementer's concrete args. A method-scope tv / an out-of-range index is left as-is.
    static DotKt.Bir.TypeNode SubstTv(DotKt.Bir.TypeNode t, DotKt.Bir.TypeNode[] args) => t switch
    {
        DotKt.Bir.TypeNode.Mod m => new DotKt.Bir.TypeNode.Mod(m.Req, SubstTv(m.M, args), SubstTv(m.Of, args)),
        DotKt.Bir.TypeNode.Tv { Scope: "type" } tv when args != null && tv.I >= 0 && tv.I < args.Length => args[tv.I],
        DotKt.Bir.TypeNode.Fqn { Args: { } fa } f => f with { Args = fa.Select(a => SubstTv(a, args)).ToArray() },
        DotKt.Bir.TypeNode.Nullable n => new DotKt.Bir.TypeNode.Nullable(SubstTv(n.Of, args)),
        DotKt.Bir.TypeNode.Oblivious o => o with { Of = SubstTv(o.Of, args) },
        DotKt.Bir.TypeNode.Array a => new DotKt.Bir.TypeNode.Array(SubstTv(a.Elem, args), a.Rank, a.SzArray),
        DotKt.Bir.TypeNode.ByRef b => new DotKt.Bir.TypeNode.ByRef(SubstTv(b.Of, args)),
        DotKt.Bir.TypeNode.Ptr pointer => new DotKt.Bir.TypeNode.Ptr(SubstTv(pointer.Of, args)),
        DotKt.Bir.TypeNode.FnPtr pointer => pointer with {
            Ret = SubstTv(pointer.Ret, args), Params = pointer.Params.Select(p => SubstTv(p, args)).ToArray(),
        },
        DotKt.Bir.TypeNode.Fn fn => fn with {
            Ret = SubstTv(fn.Ret, args), Params = fn.Params.Select(p => SubstTv(p, args)).ToArray(),
            Recv = fn.Recv == null ? null : SubstTv(fn.Recv, args),
            Ctx = fn.Ctx?.Select(type => SubstTv(type, args)).ToArray(),
        },
        _ => t,
    };

    // The `(object, IntPtr)` delegate constructor. For a delegate type instantiated with a user TypeBuilder
    // (e.g. `Func<int, Point>` where Point is still being emitted), plain reflection `GetConstructor` throws
    // ("generic instantiation does not support resolving members"); TypeBuilder.GetConstructor bridges it. This
    // unblocks delegates/refs whose signature mentions a user type (`::Ctor`, unbound `Class::method`, lambdas
    // returning a user class).
    static bool ContainsTypeBuilder(Type t)
    {
        // `IsGenericParameter` (not just `is GenericTypeParameterBuilder`): the new Reflection.Emit hands generic
        // params read back off a constructed type (via GetElementType/GetGenericArguments) as a normalized param type
        // that fails the `is`-check yet still needs TypeBuilder.GetX to encode (e.g. `Func<E[]>` in a generic method).
        if (t is TypeBuilder || t is GenericTypeParameterBuilder || t.IsGenericParameter) return true;
        if (t.HasElementType) return ContainsTypeBuilder(t.GetElementType());
        // `GetGenericArguments().Length > 0`, NOT `IsGenericType`: IsGenericType is UNRELIABLE for a TypeBuilderInstantiation
        // (a runtime-def generic like `Func<E[]>` instantiated over builder args) — version-dependent across Reflection.Emit
        // (SDK 10.0.101 reports TRUE, older builds reported FALSE), so keying on it would intermittently skip the recursion
        // that finds the nested builder/param. The generic-arg list is always populated, so it is the robust discriminator.
        if (!t.IsGenericParameter && t.GetGenericArguments().Length > 0)
        {
            // A CONSTRUCTED generic whose open definition is a TypeBuilder (e.g. `Iterator<int>` while Iterator is being
            // emitted) is a TypeBuilderInstantiation: resolving its members needs TypeBuilder.GetX, yet it is not itself
            // `is TypeBuilder`. Detect it via its definition (catches e.g. `Func<Iterator<int>>` through recursion).
            if (t.GetGenericTypeDefinition() is TypeBuilder) return true;
            foreach (var a in t.GetGenericArguments()) if (ContainsTypeBuilder(a)) return true;
        }
        return false;
    }

    // ---- BCL interop (@Clr) via reflection ----
    // A shared compiler-synthetic type that, once verified cross-assembly, is emitted ONCE (public) in the rt stdlib
    // dll and REFERENCED by app assemblies instead of re-synthesized per-assembly (canonicalization), so a value
    // crossing the app<->rt boundary keeps ONE CLR identity. CharSequence first; extend as each synthetic is verified.
    // (`dotkt$KProperty`/`dotkt$KPropertyImpl` — formerly listed here — are RETIRED, #70: `kotlin.reflect.KProperty*`
    // is now a REAL rt-stdlib interface and `kotlin.reflect.ClrPropertyStub` a REAL rt-stdlib class, both referenced
    // — not re-synthesized per-assembly — so no canonicalization is needed for either.)
    // #68: stamp the STANDARD [System.Runtime.CompilerServices.CompilerGenerated] on a compiler-generated type — the
    // generated signal read from the `generated:true` BIR flag (and applied to ilemit's OWN synthetics too), so dll2klib
    // skips generated types by attribute rather than by `dotkt$` name-sniffing.
    internal void StampCompilerGenerated(TypeBuilder tb) =>
        SetAttribute(tb.SetCustomAttribute,
            // member-lookup-residual: metadata the output format obliges: an attribute the emitter stamps to DESCRIBE the assembly, not a call any program makes
            Bcl("System.Runtime.CompilerServices.CompilerGeneratedAttribute").GetConstructor(Type.EmptyTypes), Array.Empty<Type>());

    // #68: same stamp for an ilemit-authored generated METHOD (the covar/dim* variance-bridge synthetics, the reverse-
    // enumerator adapter's own methods) — one consistent `dotkt$` + [CompilerGenerated] marking for every synthetic member.
    internal void StampCompilerGenerated(MethodBuilder mb) =>
        SetAttribute(mb.SetCustomAttribute,
            // member-lookup-residual: metadata the output format obliges: an attribute the emitter stamps to DESCRIBE the assembly, not a call any program makes
            Bcl("System.Runtime.CompilerServices.CompilerGeneratedAttribute").GetConstructor(Type.EmptyTypes), Array.Empty<Type>());

    // An unscoped CIR type names a TypeDef of this output or an ECMA primitive token, nothing else: bir2cir writes
    // the defining assembly onto every type that names a referenced declaration (docs/bir-cir-spec.md §2.2.1), so a
    // name without one is never looked up in the compile references. A reference namesake of a local type therefore
    // cannot capture its unscoped uses, and a referenced type that arrives unscoped is an earlier layer's drop.
    Type UnscopedType(string name, int arity = 0)
    {
        if (arity == 0 && DotKt.Toolchain.ExactReferenceTypeName.IsPrimitiveName(name)) return _target.CoreType(name);
        if (EmittedDefinition(name, arity) is { } local) return local.AsType;
        throw new InvalidOperationException(
            $"ilemit: unscoped CIR type '{name}'{(arity == 0 ? "" : "`" + arity)} names no TypeDef of '{_asmName}'. "
            + "A referenced type must carry its defining assembly; an unscoped one is an earlier layer's drop");
    }

    // A generic call carries the complete open declaration as a memberRef. Resolve it exactly, then apply the call's
    // MethodSpec arguments; the instantiation does not change which declaration was selected by bir2cir.
    /// <summary>
    /// The generic method a `clrGeneric*` call names, instantiated with the node's own type arguments.
    /// </summary>
    /// <remarks>
    /// The DEFINITION is a lookup — the reference names it. The instantiation is not part of which declaration is
    /// meant (ECMA II.9.8 puts it on the method spec), so it is applied here, to whatever the reference named.
    /// </remarks>
    MethodInfo ResolveGenericMethod(Type type, string name, Type[] typeArgs, DotKt.Bir.MemberRefNode reference, bool instance = false)
    {
        if (PrimaryFromRef(reference) is MethodInfo definition)
        {
            RequireMethodArity(definition, typeArgs.Length, $"generic call to {type?.FullName}.{name}");
            return ConstructedMethod(definition, typeArgs);
        }
        throw new InvalidOperationException(
            $"ilemit: generic call to {type?.FullName}.{name}<{typeArgs.Length}> carries no resolved member "
            + "reference. Every external member arrives named; a node without one is an earlier-layer drop");
    }

}
