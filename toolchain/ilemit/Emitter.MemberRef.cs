// #370: resolving the ONE scalar member reference CIR carries, exactly.
//
// bir2cir resolved a Kotlin operation to a single declaration in the target reference universe and wrote that
// answer down. This reads it back. There is no selection here and there must never be: the declaring type is
// stated with its assembly, so it is looked up in that assembly; the member's own signature is stated in full,
// so the one declaration whose signature equals it is the answer. No name-only fallback, no arity probe, no
// assignability, no most-derived rule, no host reflection — each of those exists to CHOOSE between candidates,
// and the choosing already happened.
//
// Zero matches means the document and the reference set disagree, and the message says so with the complete
// reference — an emitter that reports "member not found" without saying which member is the reason a target
// mismatch takes an afternoon. More than one match means two declarations share a signature the reference
// cannot tell apart, which is a defect in the identity, not a cue to pick.
//
using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using DotKt.Cir;
using DotKt.Bir;

sealed partial class Emitter
{
    /// <summary>Every key a resolved member reference can ride on. The counting below is keyed on this set.</summary>

    readonly Dictionary<string, MemberInfo> _wellKnown = new(StringComparer.Ordinal);

    /// <summary>Exact constructed member operands whose identity a resolved reference supplied.</summary>
    readonly HashSet<string> _provenance = new(StringComparer.Ordinal);
    readonly HashSet<MemberInfo> _provenanceViews = new(ReferenceEqualityComparer.Instance);
    /// <summary>Set once the check has something to check against; before that every build would trip it.</summary>
    bool _auditArmed;

    /// <summary>
    /// Record that this member's identity came from somewhere #370 sanctions.
    /// </summary>
    /// <remarks>
    /// Three previous versions of the residual gate matched SOURCE SHAPES — a name written, a name computed, a
    /// candidate set filtered — and each one reported green while a shape it did not match was live. Shapes are
    /// endless; the property is not. This records provenance at the few places identity legitimately comes from,
    /// and the emit chokepoints check it, so HOW a member was found stops mattering.
    /// </remarks>
    MemberInfo Sanction(MemberInfo member)
    {
        // A token identifies only the open declaration. Include the fully constructed owner and MethodSpec
        // arguments so a carried List<string>.M cannot authorize a reflection-selected List<object>.M that happens
        // to share its MethodDef token. Mechanical re-anchoring and MethodSpec construction propagate this mark.
        _provenanceViews.Add(member);
        if (ProvenanceKey(member) is { } key) _provenance.Add(key);
        return member;
    }

    T Sanction<T>(T member) where T : MemberInfo { Sanction((MemberInfo)member); return member; }

    bool IsSanctioned(MemberInfo member) =>
        _provenanceViews.Contains(member)
        || ProvenanceKey(member) is { } key && _provenance.Contains(key);

    static bool IsLocallyAuthored(MemberInfo member)
    {
        try
        {
            var declaration = UnwrapSignatureView(member) ?? member;
            return declaration.Module is ModuleBuilder
                || declaration.DeclaringType is TypeBuilder;
        }
        catch { return false; }
    }

    FieldInfo LinkField(TypeNode owner, string name, OptionalField<MemberRefNode> reference, OptionalField<int> localSlot,
        bool? isStatic, out Type fieldType, string position)
    {
        if (reference.IsNull || localSlot.IsNull || reference.HasValue == localSlot.HasValue)
            throw new InvalidOperationException($"ilemit: {position} requires exactly one selected local or external FieldDef");
        if (localSlot.HasValue)
            return LinkLocalField(owner, name, localSlot.Value, isStatic, out fieldType, position);
        var field = LinkExternalField(reference.Value, isStatic, position, owner == null ? null : MapType(owner));
        fieldType = FieldTypeOf(field);
        return field;
    }

    FieldInfo LinkExternalField(MemberRefNode reference, bool? isStatic, string position, Type owner)
    {
        var field = RequiredRef<FieldInfo>(reference, position);
        if (isStatic.HasValue && field.IsStatic != isStatic.Value)
            throw new InvalidOperationException($"ilemit: {position} does not match its selected FieldDef's staticness");
        return owner == null ? field : RequireDeclaringType(field, owner, position, allowBase: true);
    }

    static void RejectFieldSlotOnAccessor(OptionalField<int> slot)
    {
        if (slot.IsPresent)
            throw new InvalidOperationException("ilemit: a field accessor cannot also select a local FieldDef");
    }

    string ProvenanceKey(MemberInfo member)
    {
        try
        {
            var declaration = UnwrapSignatureView(member) ?? member;
            var methodArgs = member is MethodInfo { IsConstructedGenericMethod: true } method
                ? method.GetGenericArguments() : Type.EmptyTypes;
            return declaration.Module.Assembly.FullName + "|" + declaration.Module.ScopeName + "|"
                + declaration.MetadataToken + "|" + ProvenanceTypeIdentity(member.DeclaringType) + "|"
                + string.Join(",", methodArgs.Select(ProvenanceTypeIdentity));
        }
        catch { return null; }
    }

    string ProvenanceTypeIdentity(Type type)
    {
        if (type == null) return "<none>";
        if (type.IsGenericParameter)
            return (IsMethodScoped(type) ? "!!" : "!") + type.GenericParameterPosition;
        if (type.HasElementType)
            return type.IsArray
                ? ProvenanceTypeIdentity(type.GetElementType()) + (type.GetArrayRank() == 1 && !type.IsSZArray
                    ? "[*]" : "[" + new string(',', type.GetArrayRank() - 1) + "]")
                : ProvenanceTypeIdentity(type.GetElementType()) + (type.IsByRef ? "&" : "*");
        if (type.IsConstructedGenericType)
            return ProvenanceTypeIdentity(type.GetGenericTypeDefinition()) + "["
                + string.Join(",", type.GetGenericArguments().Select(ProvenanceTypeIdentity)) + "]";
        // Reflection.Emit TypeBuilder throws for AssemblyQualifiedName until the type is persisted. Local signature
        // views still need a stable provenance identity while bodies are emitted, where FullName is the authored
        // assembly-local identity (duplicate FullNames cannot be defined in one module).
        string assemblyQualifiedName = null;
        try { assemblyQualifiedName = type.AssemblyQualifiedName; } catch (NotSupportedException) { }
        return assemblyQualifiedName ?? type.FullName ?? type.Name;
    }

    /// <summary>
    /// Refuse to encode an EXTERNAL member whose identity no resolved reference supplied.
    /// </summary>
    /// <remarks>
    /// A member of the assembly under construction has no reference to come from — that is the local axis (#395).
    /// Everything else reaching an operand or a MethodImpl must have arrived named.
    /// </remarks>
    void AuditExternal(MemberInfo member, string position)
    {
        if (!_auditArmed || member == null) return;
        try
        {
            var m = UnwrapSignatureView(member);
            if (m == null || IsLocallyAuthored(member)) return;         // being built here
            if (IsSanctioned(member)) return;
            throw new InvalidOperationException(
                $"ilemit: {position} names the external member {Describe(m)}, whose identity no resolved reference "
                + "supplied. Every external member ilemit consumes must arrive through a resolved CIR reference or "
                + "the emitter-owned fixed-member table; this member is an earlier-layer drop.");
        }
        catch (InvalidOperationException) { throw; }
        catch { /* a member whose module cannot be read cannot be audited */ }
    }

    /// <summary>
    /// Load the document's table of fixed BCL members — the ones a Kotlin operation EXPANDS into.
    /// </summary>
    /// <remarks>
    /// The source wrote none of them, and that is not the test. The test is whether an EXTERNAL member reaches a
    /// CIL operand, which it does for every entry here. They take no per-site decision — same member every time,
    /// no type arguments, no overload picked from context — so one table per document says them all, and the
    /// emitter keeps the expansion while the member arrives named.
    /// </remarks>
    void LoadWellKnown(IEnumerable<CirFileDeclaration> files)
    {
        _auditArmed = true;
        foreach (var file in files)
        {
            if (!file.WellKnownRefs.HasValue) continue;
            foreach (var entry in file.WellKnownRefs.Value)
            {
                if (entry.Value == null) continue;
                if (!WellKnownRoles.Contains(entry.Key, StringComparer.Ordinal))
                    throw new InvalidOperationException(
                        $"ilemit: fixed-member table contains unknown role '{entry.Key}'");
                try
                {
                    var resolved = ResolveMemberRef(entry.Value);
                    // Every document states the same fixed member for a role. Taking the first and skipping the
                    // rest would make a disagreement invisible — and a disagreement means two documents were
                    // resolved against different reference sets, which is worth stopping for.
                    if (_wellKnown.TryGetValue(entry.Key, out var already))
                    {
                        if (already.MetadataToken != resolved.MetadataToken || already.Module != resolved.Module)
                            throw new InvalidOperationException(
                                $"ilemit: two documents name different members for the fixed-member role "
                                + $"`{entry.Key}`: {Describe(already)} and {Describe(resolved)}");
                        continue;
                    }
                    _wellKnown[entry.Key] = Sanction(resolved);
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException(
                        $"ilemit: the document's `{entry.Key}` reference does not resolve: {ex.Message}", ex);
                }
            }
        }
        var missing = WellKnownRoles.Where(role => !_wellKnown.ContainsKey(role)).ToArray();
        if (missing.Length != 0)
            throw new InvalidOperationException(
                $"ilemit: fixed-member table is incomplete; missing role(s): {string.Join(", ", missing)}");
    }

    // Frozen in lockstep with ClrMemberResolution.WellKnownMembers/WellKnownCtors and the schema validator. The
    // table is assembly-wide at consumption time: documents may repeat it, but their union must be complete even
    // when a role happens not to be exercised by this particular program.
    static readonly string[] WellKnownRoles =
    {
        "String.ConcatArray", "Type.FromHandle", "Object.GetType", "Object.ToString", "Object.GetHashCode",
        "Object.Equals", "Enum.GetValues", "Enum.Parse",
        "Object.ctor",
        "IndexOutOfRangeException.ctor",
        "NullableT.ctor", "SpanT.ctorPointer",
    };

    // Instantiating a fixed constructor may change its owner application,
    // never its declaring type or which declaration was selected.
    ConstructorInfo AnchorOn(Type owner, ConstructorInfo declaration)
    {
        if (!owner.IsConstructedGenericType || owner.GetGenericTypeDefinition() != declaration.DeclaringType)
            throw new InvalidOperationException(
                $"ilemit: cannot apply the selected constructor {Describe(declaration)} to '{owner}'");
        var anchored = ContainsTypeBuilder(owner) ? AnchorConstructor(owner, declaration)
            : ReflectOnConstructed(owner, declaration) as ConstructorInfo
                ?? throw new InvalidOperationException(
                    $"ilemit: '{owner}' does not contain the selected constructor {Describe(declaration)}");
        return IsSanctioned(declaration) ? Sanction(anchored) : anchored;
    }

    /// <summary>The fixed BCL member a role names. Absent means the producer did not state it.</summary>
    T WellKnown<T>(string role) where T : MemberInfo =>
        _wellKnown.TryGetValue(role, out var m) && m is T typed ? typed
            : throw new InvalidOperationException(
                $"ilemit: the expansion needs the `{role}` member, which this document does not name. Every "
                + "external member an operand encodes arrives resolved");

    /// <summary>
    /// The member a REQUIRED carrier names. The schema makes these mandatory, so a node without one is a
    /// producer defect, and falling back to a search would be the emitter deciding whether the build survives —
    /// the exact arrangement this change removes everywhere else.
    /// </summary>
    T RequiredRef<T>(MemberRefNode reference, string operation) where T : MemberInfo
        => PrimaryFromRef(reference) as T
            ?? throw new InvalidOperationException($"ilemit: {operation} has no resolved member reference");

    // A physical owner is the complete application, not just the open
    // declaration. Compare after linking so forwarded TypeRefs agree.
    T RequireDeclaringType<T>(T member, Type owner, string operation, bool allowBase = false) where T : MemberInfo
    {
        if (owner.IsGenericTypeDefinition || (!SameEmittedType(owner, member.DeclaringType) &&
            !(allowBase && Reaches(owner, member.DeclaringType, interfaces: false))))
            throw new InvalidOperationException($"ilemit: {operation} does not target the selected constructed type");
        return member;
    }

    /// <summary>The member a reference names, resolved exactly. Never a search.</summary>
    MemberInfo ResolveMemberRef(MemberRefNode reference)
    {
        // Whatever this returns came from a reference; record it before anything wraps or anchors it.
        var owner = OpenOwnerOf(reference);
        MemberInfo found = reference.Kind == MemberRefNode.Kinds.Field
            ? MatchField(owner, reference)
            : (MemberInfo)MatchMethodBase(owner, reference);
        if (found is MethodBase declaration && HasOrderedSlots(reference) && !_orderedDeclarations.ContainsKey(declaration))
        {
            var native = NativeSignatures.ExactMethod(declaration);
            _orderedDeclarations.Add(declaration, new(native.Return, native.Parameters));
        }
        return found;
    }

    /// <summary>The DECLARING type, resolved in the assembly the reference names — never searched for.</summary>
    Type OpenOwnerOf(MemberRefNode reference)
    {
        var declaring = (TypeNode.Fqn)reference.DeclaringType;
        if (string.Equals(reference.Assembly, _asmName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"ilemit: {reference.Describe()} refers to the output assembly; its member must use a local definition link");
        if (declaring.KotlinAssembly != null || declaring.ProducerRelative != null)
            throw new InvalidOperationException($"Kotlin declaration '{declaring.Name}' reached CIR without a physical owner");
        Type owner;
        try
        {
            owner = _target.ResolveType(declaring.Name, reference.Assembly);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                $"ilemit: the declaring type of {reference.Describe()} is absent from the target reference set: {ex.Message}", ex);
        }
        if (declaring.Assembly is { } scope && _target.ResolveType(declaring.Name, scope) != owner)
            throw new InvalidOperationException($"conflicting declaring type scopes '{reference.Assembly}' and '{scope}'");
        return owner;
    }

    // DeclaredOnly, always: the reference states which type DECLARES the member, so an inherited namesake on
    // that type is a different member and must not be a candidate. This is also why no base walk or interface
    // fan-out appears anywhere in this file.
    const BindingFlags DeclaredMembers =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    MethodBase MatchMethodBase(Type owner, MemberRefNode reference)
    {
        // member-lookup-residual: exact memberRef decoding — the complete carried signature is the predicate, not a selector.
        var candidates = new List<MethodBase>();
        if (reference.Kind == MemberRefNode.Kinds.Ctor)
            // member-lookup-residual: exact memberRef decoding by complete carried signature.
            candidates.AddRange(owner.GetConstructors(DeclaredMembers));
        else
            // member-lookup-residual: exact memberRef decoding by complete carried signature.
            candidates.AddRange(owner.GetMethods(DeclaredMembers));
        // A reference names a member in another assembly. Private/assembly-only MethodDefs cannot be
        // the target of such a MemberRef, and a compiler-generated explicit MethodImpl body may legally
        // share its name+signature with the public declaration it implements. Accessibility is therefore
        // part of the external-link boundary even though it is not part of the CLR signature blob.
        candidates = candidates.Where(m => m.IsPublic || m.IsFamily || m.IsFamilyOrAssembly).ToList();
        var hits = candidates.Where(m => SignatureEquals(m, reference)).ToList();
        if (hits.Count == 1) return hits[0];
        // member-lookup-residual: diagnostic-only same-name list after exact memberRef matching failed.
        throw Mismatch(reference, owner, hits.Count, candidates.Where(m => m.Name == reference.Name));
    }

    FieldInfo MatchField(Type owner, MemberRefNode reference)
    {
        // As for methods above, private/assembly-only fields cannot be linked from another assembly. A producer
        // naming one is not a valid way to bypass CLR accessibility (cross-module Kotlin access must lower earlier).
        // member-lookup-residual: exact memberRef decoding — name plus complete carried field type is one identity.
        var candidates = owner.GetFields(DeclaredMembers)
            .Where(field => field.IsPublic || field.IsFamily || field.IsFamilyOrAssembly).ToArray();
        var ordered = OrderedSlot(reference.ReturnType);
        var signature = ordered ? DefinitionSigCanon(reference.ReturnType, ExternalSignatureTypeDefinition) : null;
        // member-lookup-residual: decode the exact MemberRef by name and full CLR signature on the selected TypeDef.
        var hits = candidates.Where(field => field.Name == reference.Name && CompareSignature(field)).ToList();
        if (hits.Count == 1)
        {
            var field = hits[0];
            if (ordered) _orderedFieldDeclarations.TryAdd((field.Module, field.MetadataToken), reference.ReturnType);
            return field;
        }
        // member-lookup-residual: diagnostic-only same-name list after exact memberRef matching failed.
        throw Mismatch(reference, owner, hits.Count, candidates.Where(field => field.Name == reference.Name));

        bool CompareSignature(FieldInfo field)
        {
            if (ordered)
                return DefinitionSigCanon(NativeSignatures.ExactField(field), ExternalSignatureTypeDefinition) == signature;
            return NativeSignatures.Field(field) is { } native ? native == reference.ReturnType
                : TypeRefEquals(reference.ReturnType, field.FieldType, field.GetModifiedFieldType());
        }
    }

    bool SignatureEquals(MethodBase member, MemberRefNode reference)
    {
        if (!string.Equals(member.Name, reference.Name, StringComparison.Ordinal)) return false;
        if ((member.IsGenericMethod ? member.GetGenericArguments().Length : 0) != reference.GenericArity) return false;
        bool vararg = (member.CallingConvention & CallingConventions.VarArgs) != 0;
        var convention = vararg
            ? (member.IsStatic ? MemberRefNode.VarargStatic : MemberRefNode.VarargInstance)
            : (member.IsStatic ? MemberRefNode.Static : MemberRefNode.Instance);
        if (!string.Equals(convention, reference.CallingConvention, StringComparison.Ordinal)) return false;
        // Ordered modifiers and function pointers require the exact MethodDef
        // reader. Compare type spellings by their physical definition in both cases.
        var exactModifiers = HasOrderedSlots(reference);
        var exact = exactModifiers ? NativeSignatures.TryExactMethod(member) : NativeSignatures.Method(member);
        if (exactModifiers && exact == null) return false;
        if (exact is { } actual)
        {
            var requested = reference.ParameterTypes ?? [];
            string Key(TypeNode type) => DefinitionSigCanon(type, ExternalSignatureTypeDefinition);
            return actual.Parameters.Select(Key).SequenceEqual(requested.Select(Key))
                && (member is ConstructorInfo || Key(actual.Return) == Key(reference.ReturnType));
        }
        var parameters = member.GetParameters();
        var declared = reference.ParameterTypes ?? System.Array.Empty<TypeNode>();
        if (parameters.Length != declared.Length) return false;
        for (int i = 0; i < parameters.Length; i++)
            if (!TypeRefEquals(declared[i], parameters[i].ParameterType, parameters[i].GetModifiedParameterType()))
                return false;
        if (member is MethodInfo method)
        {
            var returnParameter = method.ReturnParameter;
            if (!TypeRefEquals(reference.ReturnType, method.ReturnType, returnParameter.GetModifiedParameterType()))
                return false;
        }
        return true;
    }

    readonly NativeSignatureReader NativeSignatures;

    Type ExternalSignatureTypeDefinition(TypeNode.Fqn type)
    {
        // A declaration in a reference cannot name the current output by
        // an unscoped leaf. In particular primitive nodes from ECMA have
        // no assembly qualifier; they cannot pick a local namesake.
        var name = type.Name;
        if (type.Args is { Length: > 0 } args && !name.Contains('`')) name += "`" + args.Length;
        return type.Assembly is { } assembly ? _target.ResolveType(name, assembly) : UnscopedSignatureLeaf(name);
    }

    // Native signatures that reflection cannot express are decoded from the
    // actual MethodDef/FieldDef. Normalize their nominal leaves in the target
    // universe, in the same scope-bearing vocabulary as the supplied signature.
    TypeNode.Fqn NativeSignatureLeaf(string scope, string name)
    {
        var assembly = new AssemblyName(scope).Name;
        var definition = _target.ResolveType(name, assembly);
        return new TypeNode.Fqn(definition.FullName) { Assembly = definition.Assembly.GetName().Name };
    }

    // The modified reflection view retains modifiers on elements and generic arguments.
    // Its ordinary companion supplies the nominal identity used by target-universe lookup.
    bool SlotModifiersEqual(ref TypeNode declared, Type modified)
    {
        var required = modified?.GetRequiredCustomModifiers() ?? Type.EmptyTypes;
        var optional = modified?.GetOptionalCustomModifiers() ?? Type.EmptyTypes;
        if (declared is not TypeNode.Mod) return required.Length == 0 && optional.Length == 0;
        var wantRequired = new List<TypeNode>();
        var wantOptional = new List<TypeNode>();
        while (declared is TypeNode.Mod mod)
        {
            (mod.Req ? wantRequired : wantOptional).Add(mod.M);
            declared = mod.Of;
        }
        return ModifiersEqual(wantRequired, required) && ModifiersEqual(wantOptional, optional);
    }

    bool ModifiersEqual(List<TypeNode> declared, Type[] actual)
    {
        if (declared.Count != actual.Length) return false;
        // Reflection's two lists are SETS, so membership is what can be compared; order between them is not a
        // fact either side reliably has.
        var remaining = actual.ToList();
        foreach (var want in declared)
        {
            int index = remaining.FindIndex(a => TypeRefEquals(want, a));
            if (index < 0) return false;
            remaining.RemoveAt(index);
        }
        return true;
    }

    bool TypeRefEquals(TypeNode declared, Type actual, Type modified = null)
    {
        if (!SlotModifiersEqual(ref declared, modified)) return false;
        switch (declared)
        {
            case TypeNode.ByRef byRef:
                return actual.IsByRef && TypeRefEquals(byRef.Of, actual.GetElementType(), modified?.GetElementType());
            case TypeNode.Ptr pointer:
                return actual.IsPointer && TypeRefEquals(pointer.Of, actual.GetElementType(), modified?.GetElementType());
            case TypeNode.Array array:
            {
                if (!actual.IsArray) return false;
                bool sz; try { sz = actual.IsSZArray; } catch { sz = true; }
                int rank; try { rank = actual.GetArrayRank(); } catch { rank = 1; }
                // `T[]` and `T[*]` are different types; the reference says which by whether it states a rank.
                if (array.SzArray != sz || (!array.SzArray && array.Rank != rank)) return false;
                return TypeRefEquals(array.Elem, actual.GetElementType(), modified?.GetElementType());
            }
            case TypeNode.Tv variable:
                if (!actual.IsGenericParameter) return false;
                bool method = actual.DeclaringMethod != null;
                return (variable.Scope == "method") == method
                    && variable.I == actual.GenericParameterPosition;
            case TypeNode.Nullable nullable:
                return actual.IsGenericType && !actual.IsGenericTypeDefinition
                    && actual.GetGenericTypeDefinition()?.FullName == "System.Nullable`1"
                    && TypeRefEquals(nullable.Of, actual.GetGenericArguments()[0], modified?.GetGenericArguments()[0]);
            case TypeNode.Fqn named:
            {
                if (named.KotlinAssembly != null)
                    throw new InvalidOperationException($"Kotlin declaration '{named.Name}' reached a CIR member signature without a physical owner");
                bool MatchesName(Type target) => named.Assembly == null
                    ? NameEquals(named.Name, target) : _target.ResolveType(named.Name, named.Assembly) == target;
                if (named.Args is { Length: > 0 })
                {
                    if (!actual.IsGenericType || actual.IsGenericTypeDefinition) return false;
                    var definition = actual.GetGenericTypeDefinition();
                    if (!MatchesName(definition)) return false;
                    var arguments = actual.GetGenericArguments();
                    var modifiedArguments = modified?.GetGenericArguments();
                    if (arguments.Length != named.Args.Length) return false;
                    for (int i = 0; i < arguments.Length; i++)
                        if (!TypeRefEquals(named.Args[i], arguments[i], modifiedArguments?[i])) return false;
                    return true;
                }
                return MatchesName(actual);
            }
            default:
                throw new NotSupportedException(
                    $"ilemit: a member reference signature cannot contain a `{declared?.GetType().Name}` type");
        }
    }

    // A signature LEAF carries the assembly of the TypeDef the target declaration names, exactly as a TypeRef does
    // (forwarding included), so it is compared by identity, never by spelling. Only the ECMA primitive tokens and
    // the document's canonical `void` stay unscoped; any other unscoped leaf is an earlier layer's drop.
    bool NameEquals(string name, Type actual)
    {
        if (actual == null) return false;
        var resolved = UnscopedSignatureLeaf(name);
        return ReferenceEquals(resolved, actual) || resolved == actual;
    }

    Type UnscopedSignatureLeaf(string name)
    {
        if (name == "void") return _target.CoreType("System.Void");
        if (DotKt.Toolchain.ExactReferenceTypeName.IsPrimitiveName(name)) return _target.CoreType(name);
        throw new InvalidOperationException(
            $"ilemit: a member reference signature names '{name}' without its assembly; "
            + "a referenced type must carry its defining assembly");
    }

    InvalidOperationException Mismatch(MemberRefNode reference, Type owner, int hitCount, IEnumerable<MemberInfo> sameName)
    {
        var sb = new StringBuilder();
        sb.Append("ilemit: ").Append(hitCount == 0
            ? "no member of the target reference set matches "
            : $"{hitCount} members of the target reference set match ");
        sb.Append(reference.Describe());
        sb.Append(hitCount == 0
            ? " — the document and the reference set disagree about this member."
            : " — two declarations share a signature this reference cannot tell apart.");
        var named = sameName.Take(8).ToList();
        if (named.Count > 0)
        {
            sb.Append(" Declared on ").Append(owner.FullName).Append(" under that name: ");
            sb.Append(string.Join("; ", named.Select(m => m.ToString())));
        }
        return new InvalidOperationException(sb.ToString());
    }

    // ---- exact scalar-reference linkage ---------------------------------------------------------------

    /// <summary>
    /// The member this node's reference names, or null when the operation is permitted to target a member
    /// emitted by this compilation. Required external-reference callers wrap this in RequiredRef and fail closed;
    /// no legacy owner/name/signature descriptor is consulted.
    /// </summary>
    MemberInfo PrimaryFromRef(MemberRefNode reference) => reference == null ? null
        : Sanction(AnchorOnUseSite(ResolveMemberRef(reference), reference));

    /// <summary>
    /// The reference names a DECLARATION, which lives on the open definition; the call is on the use site's
    /// INSTANTIATION of it, which the reference states in `declaringType.args`. Putting the declaration back
    /// on that instantiation is mechanical — it is the one thing the reference deliberately does not
    /// pre-compute, because a MemberRef's signature is the uninstantiated one (ECMA II.9.8) and the
    /// instantiation belongs to the type spec built around it.
    /// </summary>
    MemberInfo AnchorOnUseSite(MemberInfo declaration, MemberRefNode reference)
    {
        // A definition can only be instantiated with its OWN arity, and an operand's declarer always states that
        // instantiation: arguments on a non-generic declarer and a generic declarer without its arguments both
        // describe a declarer other than the one selected. Emitting the declaration anyway would write an open
        // generic token where a constructed one belongs, or drop arguments the producer meant. Say which
        // reference, and stop.
        var definition = declaration.DeclaringType;
        var args = (reference.DeclaringType as TypeNode.Fqn)?.Args ?? [];
        var arity = definition is { IsGenericTypeDefinition: true } ? definition.GetGenericArguments().Length : 0;
        if (arity != args.Length)
            throw new InvalidOperationException(
                $"ilemit: {reference.Describe()} instantiates its declarer with {args.Length} argument(s), but "
                + $"{definition?.FullName} declares {arity}");
        if (arity == 0) return declaration;
        Type owner;
        try { owner = ConstructedType(definition, args.Select(MapType).ToArray()); }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                $"ilemit: {reference.Describe()} cannot be anchored on its declarer's instantiation — "
                + $"{ex.GetType().Name}: {ex.Message}", ex);
        }
        if (owner == null || owner == definition) return declaration;
        // A constructed owner made entirely of target types is an ordinary reflection type: its members are
        // reachable directly, and the same metadata token identifies the declaration on it. The Anchor*
        // helpers next door are for the other case — an owner built over a TypeBuilder, which cannot be
        // reflected and needs a signature view instead.
        var reflected = ReflectOnConstructed(owner, declaration);
        if (reflected != null) return reflected;
        return declaration switch
        {
            ConstructorInfo constructor => AnchorConstructor(owner, constructor),
            MethodInfo method => AnchorMethod(owner, method),
            FieldInfo field => AnchorField(owner, field),
            _ => declaration,
        };
    }

    static MemberInfo ReflectOnConstructed(Type owner, MemberInfo declaration)
    {
        try
        {
            // member-lookup-residual: mechanical re-anchoring by module+metadata token, never member selection.
            IEnumerable<MemberInfo> candidates = declaration switch
            {
                ConstructorInfo => owner.GetConstructors(DeclaredMembers), // member-lookup-residual: token re-anchor
                MethodInfo => owner.GetMethods(DeclaredMembers),           // member-lookup-residual: token re-anchor
                FieldInfo => owner.GetFields(DeclaredMembers),             // member-lookup-residual: token re-anchor
                _ => null,
            };
            if (candidates == null) return null;
            foreach (var candidate in candidates)
                if (candidate.MetadataToken == declaration.MetadataToken && candidate.Module == declaration.Module)
                    return candidate;
        }
        catch { }
        return null;
    }

    // A signature view is a description of a member on a constructed owner, not a member the metadata declares:
    // it has no token of its own, so a comparison has to look at the declaration it describes. Which member it
    // is and which owner it is being viewed on are separate questions, and only the first one is asked here.
    static MemberInfo UnwrapSignatureView(MemberInfo member) => member switch
    {
        SignatureMethod view => view.Declaration,
        SignatureConstructor view => view.Declaration,
        SignatureField view => view.Declaration,
        _ => member,
    };

    static string Describe(MemberInfo member)
    {
        try { return $"{member.DeclaringType?.FullName}::{member}"; }
        catch { return member?.Name ?? "<null>"; }
    }
}
