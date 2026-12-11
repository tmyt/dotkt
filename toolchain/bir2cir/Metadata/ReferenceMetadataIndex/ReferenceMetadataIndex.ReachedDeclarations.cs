using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// A use or an override edge names the declarations the frontend selected: its own declaration id, or — for an edge to
// a fake override, which owns no MethodDef — the real declarations that view inherits (`inheritedTargets`). Which slot
// types a consumer may state is a fact of THAT declaration, read in its declaring TypeDef's frame. The consumer names a
// different owner (the edge's owner, or the supertype it reached), so the reader also supplies the frame: the declaring
// application written in the queried owner's own type parameters, composed hop by hop along the referenced supertype
// graph. The walk only locates the TypeDef that declares an already-selected member; nothing is found by member name.
sealed partial class ReferenceMetadataIndex
{
    // `Frame` is the declaring owner's application in the queried owner's own type-parameter frame, or null when the
    // queried owner declares the member itself.
    internal sealed record ReachedDeclaration(MemberBinding Declaration, TypeNode[] Frame, TypeNode.Fqn Declarer)
    {
        internal TypeNode Map(TypeNode declared) =>
            Frame == null || declared == null ? declared : SupertypeGraph.SubstOwnerTvs(declared, Frame);
    }

    // The nearest selected declaration on every supertype path from `owner`. Paths that reach one must agree on the
    // declaration and its frame; two selected declarations on one TypeDef, or disagreeing paths, are refused. An empty
    // selection is not a lookup this reader can answer: the use or edge lost the frontend's choice.
    //
    // `cold` selects the cold entry of a suspend selection. Suspend lowering gives every suspend declaration and every
    // published inherited projection of one a second MethodDef whose identity is the Task entry's plus `|cold`; a cold
    // entry implements exactly that MethodDef, never the Task entry with the same source declaration.
    internal SlotLookup FindReachedDeclaration(TypeNode.Fqn owner, IReadOnlyList<string> declarations,
        out ReachedDeclaration reached, bool cold = false)
    {
        reached = null;
        if (declarations == null || declarations.Count == 0)
            throw new InvalidOperationException(
                $"bir2cir: slot lookup on '{owner?.Name}' names no selected declaration; the use or override edge must carry the frontend's declaration identity");
        if (owner == null) return SlotLookup.NotDeclared;
        var candidates = declarations.Select(id => _declarationById.GetValueOrDefault(cold ? id + ColdEntrySuffix : id))
            .OfType<MemberBinding>().ToArray();
        return FindReachedDeclaration(owner, candidates, new ReachedSelection(declarations, cold), out reached);
    }

    const string ColdEntrySuffix = "|cold";

    // The selected source declarations, and whether the cold entry of their suspend lowering is the one sought.
    sealed record ReachedSelection(IReadOnlyList<string> Sources, bool Cold);

    internal SlotLookup FindReachedDeclaration(TypeNode.Fqn owner, MemberBinding[] candidates,
        out ReachedDeclaration reached) => FindReachedDeclaration(owner, candidates, null, out reached);

    SlotLookup FindReachedDeclaration(TypeNode.Fqn owner, MemberBinding[] candidates,
        ReachedSelection selection, out ReachedDeclaration reached)
    {
        reached = null;
        if (candidates.Length == 0 && selection == null) return SlotLookup.NotDeclared;
        var path = new HashSet<string>(StringComparer.Ordinal)
            { NullableSlotWalkKey(owner.Name, owner.Args, owner.DeclarationAssembly != null ? owner : null) };
        return FindReachedDeclaration(owner, candidates, selection, path, out reached);
    }

    SlotLookup FindReachedDeclaration(TypeNode.Fqn current, MemberBinding[] candidates,
        ReachedSelection selection, HashSet<string> path, out ReachedDeclaration reached)
    {
        reached = null;
        var here = candidates.Where(candidate => SuppliesDeclaringFrame(current, candidate)).ToArray();
        if (here.Length > 1) return SlotLookup.Refused;
        if (here.Length == 1)
        {
            reached = new ReachedDeclaration(here[0], null, current);
            return SlotLookup.Declared;
        }
        // A Kotlin TypeDef may own a physical MethodDef for declarations it only inherits (`KProperty1.invoke(Object)`
        // for `Function1.invoke`). Its producer published that MethodDef under the projection identity of exactly
        // these selected declarations on exactly this owner, so it is the slot this owner supplies for them, nearer
        // than the ancestor that declares them in source.
        var projections = InheritedProjectionsOn(current, selection);
        if (projections.Length > 1) return SlotLookup.Refused;
        if (projections.Length == 1)
        {
            reached = new ReachedDeclaration(projections[0], null, current);
            return SlotLookup.Declared;
        }
        if (!TryReachedSupertypes(current, out var supertypes)) return SlotLookup.NotDeclared;
        foreach (var super in supertypes)
        {
            // Path-local and keyed on the TypeDef, as in the declared-slot walk: a definition repeated on one path is
            // cyclic metadata; repeated on sibling paths it is visited on each and the answers are compared.
            var key = NullableSlotWalkKey(super.Name, super.Args, super.DeclarationAssembly != null ? super : null);
            if (!path.Add(key)) continue;
            var found = FindReachedDeclaration(super, candidates, selection, path, out var above);
            path.Remove(key);
            if (found == SlotLookup.Refused) return SlotLookup.Refused;
            if (found != SlotLookup.Declared) continue;
            var superArguments = super.Args ?? Array.Empty<TypeNode>();
            var frame = above.Frame == null ? superArguments
                : above.Frame.Select(argument => SupertypeGraph.SubstOwnerTvs(argument, superArguments)).ToArray();
            var mapped = new ReachedDeclaration(above.Declaration, frame, above.Declarer);
            if (reached == null) { reached = mapped; continue; }
            if (SameDeclarationBinding(reached.Declaration, mapped.Declaration))
            {
                if (!reached.Frame.SequenceEqual(mapped.Frame)) return SlotLookup.Refused;
                continue;
            }
            // Reflection lists a type's interfaces transitively, so an overridden declaration is also met on a path
            // of its own. The declaration whose TypeDef reaches the other's overrides it; unrelated ones conflict.
            if (Overrides(mapped, reached)) reached = mapped;
            else if (!Overrides(reached, mapped)) return SlotLookup.Refused;
        }
        return reached == null ? SlotLookup.NotDeclared : SlotLookup.Declared;
    }

    // Declarations are Kotlin facts, so the walk follows Kotlin supertype edges. A Kotlin owner in a referenced
    // assembly states them as producer-authored source edges: its physical interface list names the CLR alias of an
    // aliased Kotlin interface (`IReadOnlyList<T>` for `List<T>`), which declares none of its Kotlin members. An aliased
    // owner has no TypeDef of its own at all, so its Kotlin edges are the ones recorded under its Kotlin name. A .NET
    // owner's physical graph is its own declaration graph.
    bool TryReachedSupertypes(TypeNode.Fqn current, out TypeNode.Fqn[] supertypes)
    {
        supertypes = null;
        if (current.KotlinAssembly != null)
        {
            if (IsAliasedOwner(current)) current = new TypeNode.Fqn(current.Name, current.Args);
            else if (TryReferenceSourceTypeShape(current, out _, out var sourceBase, out var sourceInterfaces))
            {
                supertypes = sourceBase == null ? sourceInterfaces : [sourceBase, .. sourceInterfaces];
                return true;
            }
        }
        if (!TryReferenceTypeShapeValue(current, out var shape)) return false;
        supertypes = Supertypes(shape).ToArray();
        return true;
    }

    // The published projection MethodDefs of `declarations` that `current` itself declares. An aliased Kotlin owner
    // has no TypeDef of its own, so no MethodDef of its private carrier is a slot of the owner.
    MemberBinding[] InheritedProjectionsOn(TypeNode.Fqn current, ReachedSelection selection)
    {
        if (selection is not { Sources.Count: > 0 } || IsAliasedOwner(current)) return [];
        var id = DeclarationIdentityBinding.InheritedProjectionId(ReflectedKotlinType.SourceName(current), selection.Sources)
            + (selection.Cold ? ColdEntrySuffix : "");
        if (!_publishedMethodById.TryGetValue(id, out var definitions)) return [];
        // The same declaring-frame test as for the selected declarations themselves, so a scoped owner names its
        // exact TypeDef and an unscoped one its recorded metadata name.
        return definitions.Values.Where(binding => SuppliesDeclaringFrame(current, binding)).ToArray();
    }

    bool Overrides(ReachedDeclaration derived, ReachedDeclaration overridden) =>
        FindReachedDeclaration(derived.Declarer, [overridden.Declaration], out var through) == SlotLookup.Declared
        && SameDeclarationBinding(through.Declaration, overridden.Declaration);

    // The nullable slot facts of the declaration a use or edge selects, written in `owner`'s own frame.
    internal bool TryNullableSlotsOfReachedDeclaration(TypeNode.Fqn owner, IReadOnlyList<string> declarations,
        string accessorKind, bool isStatic, int parameterCount, int methodArity, bool includeClosedPropertyReturn,
        bool includeUnchanged, out TypeNode declaredReturn, out TypeNode[] declaredParams, out bool[] paramsRefused, out MemberBinding selected)
    {
        declaredReturn = null;
        declaredParams = null;
        paramsRefused = null;
        selected = null;
        if (FindReachedDeclaration(owner, declarations, out var reached) != SlotLookup.Declared) return false;
        return NullableSlotsOfReachedDeclaration(reached, accessorKind, isStatic, parameterCount, methodArity,
            includeClosedPropertyReturn, includeUnchanged, out declaredReturn, out declaredParams, out paramsRefused,
            out selected);
    }

    // A native .NET member has no Kotlin declaration id; its frontend selection is the MethodDef key the use carries.
    internal bool TryNullableSlotsOfNativeDeclaration(TypeNode.Fqn owner, string nativeMethodKey, string accessorKind,
        bool isStatic, int parameterCount, int methodArity, bool includeClosedPropertyReturn, bool includeUnchanged,
        out TypeNode declaredReturn, out TypeNode[] declaredParams, out bool[] paramsRefused, out MemberBinding selected)
    {
        declaredReturn = null;
        declaredParams = null;
        paramsRefused = null;
        selected = null;
        if (owner == null || nativeMethodKey == null || ResolveNetType(owner) is not { } open) return false;
        var method = ClrDeclarationMatching.MethodForNativeKey(this, open, methodArity, !isStatic, nativeMethodKey);
        if (BindingOfMethodDef(method) is not { } binding
            || FindReachedDeclaration(owner, [binding], out var reached) != SlotLookup.Declared) return false;
        return NullableSlotsOfReachedDeclaration(reached, accessorKind, isStatic, parameterCount, methodArity,
            includeClosedPropertyReturn, includeUnchanged, out declaredReturn, out declaredParams, out paramsRefused,
            out selected);
    }

    // A runtime call bir2cir synthesized has no frontend selection: the synthesizer named the helper explicitly by
    // owner, name, generic arity and complete signature. The referenced declaration is the static method with exactly
    // that identity, so a same-named overload never answers for it.
    internal bool TryNullableSlotsOfRuntimeMethod(LocalRuntimeStaticSlot slot, string accessorKind, int parameterCount,
        int methodArity, out TypeNode declaredReturn, out TypeNode[] declaredParams, out bool[] paramsRefused)
    {
        declaredReturn = null;
        declaredParams = null;
        paramsRefused = null;
        if (!TryMembersByBirOwner(slot.Owner.Name, out var members)) return false;
        // Each slot is stated twice by the synthesizer: its shipped CLR type and, where the reference twin spells the
        // Kotlin declaration shape, that type. A declared slot must equal one of the two at its own position.
        TypeNode Key(TypeNode type) => ClrMemberResolution.SelectedPhysicalSlotKey(type, this);
        bool Slot(TypeNode declared, TypeNode physical, TypeNode kotlin) =>
            Key(declared).Equals(Key(physical)) || kotlin != null && Key(declared).Equals(Key(kotlin));
        var kotlinSignature = slot.ReferenceSignature;
        var matches = members.Where(member => member.IsStatic && member.Name == slot.Name
                && member.MethodArity == slot.GenericArity && member.ReturnTypeNode != null
                && member.ParamTypeNodes?.Length == slot.Parameters.Length
                && (kotlinSignature == null || kotlinSignature.Params.Length == slot.Parameters.Length)
                && Slot(member.ReturnTypeNode, slot.Return, kotlinSignature?.Ret)
                && member.ParamTypeNodes.Select((declared, i) =>
                    Slot(declared, slot.Parameters[i], kotlinSignature?.Params[i])).All(matched => matched))
            .Distinct().ToArray();
        if (matches.Length != 1) return false;
        return NullableSlotsOfReachedDeclaration(new ReachedDeclaration(matches[0], null, null), accessorKind,
            isStatic: true, parameterCount, methodArity, includeClosedPropertyReturn: false, includeUnchanged: false,
            out declaredReturn, out declaredParams, out paramsRefused, out _);
    }

    // An override edge to a fake override selects the declarations its view inherits. Read the one `owner` reaches
    // first, in `owner`'s frame, with the same override discipline as a directly identified slot.
    bool TryReachedOverrideSlot(TypeNode.Fqn owner, IReadOnlyList<string> declarations, bool isStatic, int argCount,
        int methodArity, TypeNode[] ownerTypeArguments, string selectedShape, bool semanticConstraints,
        string selectedPhysicalMember, bool cold, out SlotFact ret, out SlotFact[] parameters,
        out MethodSlotIdentity declaration)
    {
        ret = default;
        parameters = null;
        declaration = null;
        if (FindReachedDeclaration(owner, declarations, out var reached, cold) != SlotLookup.Declared) return false;
        var selected = reached.Declaration;
        if (selected.ParamTypeNodes?.Length != argCount || selected.IsStatic != isStatic
            || selected.MethodArity != methodArity) return false;
        var frame = reached.Frame;
        var declaringArguments = frame == null ? ownerTypeArguments
            : ownerTypeArguments == null ? null
            : frame.Select(argument => SupertypeGraph.SubstOwnerTvs(argument, ownerTypeArguments)).ToArray();
        if (!semanticConstraints && (!selected.IsVirtual || selected.IsFinal)
            || selectedShape != null && KotlinOverrideSlotBridge.MethodTypeParameterShapeKey(
                semanticConstraints ? selected.SemanticMethodTypeParams ?? selected.MethodTypeParams : selected.MethodTypeParams,
                declaringArguments, semanticConstraints ? null : PhysicalConstraintType) != selectedShape) return false;
        (ret, parameters) = ReadNullableSlots(selected, property: false, null, includeClosedPropertyReturn: false,
            includeUnchangedMethod: true, includeUnchangedMethodReturn: true,
            physicalSignature: selectedPhysicalMember != null, physicalOverride: !semanticConstraints);
        declaration = NullableMethodSlot(selected, semanticConstraints);
        if (frame == null) return true;
        ret = MapThroughSupertype(ret, frame);
        parameters = parameters.Select(parameter => MapThroughSupertype(parameter, frame)).ToArray();
        declaration = declaration with {
            TypeParams = KotlinOverrideSlotBridge.SubstituteOwnerTypeParameterConstraints(declaration.TypeParams, frame),
            SignatureParameters = declaration.SignatureParameters
                .Select(parameter => SupertypeGraph.SubstOwnerTvs(parameter, frame)).ToArray(),
        };
        return true;
    }

    // `includeUnchanged` reports a matching declaration even when it states no slot fact; a consumer that also binds
    // the declaration needs that answer.
    bool NullableSlotsOfReachedDeclaration(ReachedDeclaration reached, string accessorKind, bool isStatic,
        int parameterCount, int methodArity, bool includeClosedPropertyReturn, bool includeUnchanged,
        out TypeNode declaredReturn, out TypeNode[] declaredParams, out bool[] paramsRefused, out MemberBinding selected)
    {
        declaredReturn = null;
        declaredParams = null;
        paramsRefused = null;
        selected = reached.Declaration;
        if (selected.IsStatic != isStatic || selected.ParamTypeNodes?.Length != parameterCount
            || selected.MethodArity != methodArity
            || accessorKind != null && (selected.IsPropertyBridge || selected.AccessorKind != accessorKind))
        {
            selected = null;
            return false;
        }
        var stated = NullableSlotsOfSelectedDeclaration(selected, accessorKind != null, includeClosedPropertyReturn,
            out declaredReturn, out declaredParams, out paramsRefused);
        declaredReturn = reached.Map(declaredReturn);
        declaredParams = declaredParams.Select(reached.Map).ToArray();
        return stated || includeUnchanged;
    }
}
