using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// W1-S3 (#46 / #121) — the RESOLVED-CLR-IR carry extended to the remaining un-carried member axes: PROPERTY accessors
// (clrPropGet/clrPropSet), FIELDS (an external private-backing-field property read as a `field`/`setFieldExpr`), and
// EVENTS (clrEventAdd/clrEventRemove). Until now ilemit RE-DERIVED the member KIND at codegen (a clrPropGet reclassified
// into real-property vs public FIELD; a `field` on an external type reinterpreted into a property accessor
// accessor with a field fallback; an event's add/remove resolved via an unchecked `GetEvent`), and RE-DERIVED the
// call/callvirt/constrained dispatch from the reflected accessor. This pass makes bir2cir the sole resolver: it reads
// the owner off the ref.dll MLC (ResolveOwnerType — null for a LOCAL emitted owner, whose backing field is directly
// accessible, so that node is LEFT untouched), decides the member KIND, and authors the exact scalar memberRef plus
// dispatch. ilemit consumes those facts one-to-one — zero member-kind derivation, zero first-pick.
static partial class ClrMemberResolution
{
    // Selection is separate from owning rendering. No renderer searches again
    // or substitutes the caller's return for the foreign declaration's slot.
    sealed record NativeStorageSelection(TypeNode Owner, string Member, string Accessor,
        MemberRefNode Reference, string Dispatch, bool Write)
    {
        public TypeNode DeclaredReturn => SignatureValueTypes.Of(Reference.ReturnType);

        public TypeNode WrittenSlot => Write ? NativeStorageWrittenSlot(
            Reference.Kind, Reference.ReturnType, Reference.ParameterTypes, Reference.DeclaringType) : null;
    }

    // The declaration stamp stays open; only the stored value at this use is
    // closed, using the selected declarer's frame rather than the receiver's.
    static TypeNode NativeStorageWrittenSlot(string kind, TypeNode result, IReadOnlyList<TypeNode> parameters, TypeNode declaringType) =>
        SupertypeGraph.SubstOwnerTvs(SignatureValueTypes.Of(kind == MemberRefNode.Kinds.Field ? result : parameters[^1]),
            (declaringType as TypeNode.Fqn)?.Args ?? Array.Empty<TypeNode>());

    static NativeStorageSelection SelectNativePropertyStorage(IReadOnlySet<string> bindingLocalTypes, ReferenceMetadataIndex bindingReferences, TypeNode owner, string name,
        bool write, bool isStatic, bool superCall)
    {
        if (owner is not TypeNode.Fqn ownerFqn)
            throw new InvalidOperationException($"bir2cir: clrProp{(write ? "Set" : "Get")} owner is not a .NET FQN slot ({TypeNode.ToJson(owner)})");
        var open = ResolveOwnerType(ownerFqn, refs: bindingReferences) ?? throw new InvalidOperationException(
            $"bir2cir: clrProp{(write ? "Set" : "Get")} owner '{ownerFqn.Name}' does not resolve to a .NET type");
        var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.FlattenHierarchy
            | (isStatic ? BindingFlags.Static : BindingFlags.Instance);
        if (FindPropAccessor(open, name, write, flags) is { } accessor)
        {
            var reference = ClrMemberReferences.MemberRefOf(bindingReferences, bindingLocalTypes, accessor,
                MemberRefNode.Kinds.PropertyAccessor, open, ownerFqn.Args);
            var target = NativeAccessorReceiver(open, accessor, ownerFqn, reference);
            return new(target, "accessor", reference.Name, reference,
                isStatic ? null : Dispatch(accessor, open, superCall), write);
        }
        if (FindFieldMember(open, name, flags) is { } field)
            return new(ownerFqn, "field", null, ClrMemberReferences.FieldRefOf(bindingReferences, bindingLocalTypes, field, open, ownerFqn.Args), null, write);
        throw new InvalidOperationException($"bir2cir: no readable/writable property, accessor method, or field '{name}' on .NET type '{open}' (clrProp{(write ? "Set" : "Get")})");
    }

    static NativeStorageSelection SelectNativeFieldStorage(IReadOnlySet<string> bindingLocalTypes, ReferenceMetadataIndex bindingReferences, TypeNode owner, string name, bool write)
    {
        // Same-emission storage wins over a stale reference twin, even when the
        // earlier reference assembly exposes an inaccessible backing field.
        if (owner is not TypeNode.Fqn ownerFqn || bindingLocalTypes.Contains(ownerFqn.Name)) return null;
        var open = ResolveOwnerType(ownerFqn, refs: bindingReferences);
        if (open == null || name == null) return null;
        var accessor = FindPropAccessor(open, name, write, BindingFlags.Public | BindingFlags.Instance);
        if (accessor == null)
        {
            var widest = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance
                | BindingFlags.Static | BindingFlags.FlattenHierarchy;
            var direct = FindFieldMember(open, name, widest);
            if (direct == null && FindPropAccessor(open, name, write, widest) == null)
                throw new InvalidOperationException(
                    $"bir2cir: '{ownerFqn.Name}.{name}' is neither a field nor a property accessor on the referenced owner — "
                    + "a cross-assembly property's storage is reachable only through its accessors");
            return direct == null ? null : new(ownerFqn, null, null,
                ClrMemberReferences.FieldRefOf(bindingReferences, bindingLocalTypes, direct, open, ownerFqn.Args), null, write);
        }
        var reference = ClrMemberReferences.MemberRefOf(bindingReferences, bindingLocalTypes, accessor,
            MemberRefNode.Kinds.PropertyAccessor, open, ownerFqn.Args);
        var target = NativeAccessorReceiver(open, accessor, ownerFqn, reference);
        return new(target, "accessor", reference.Name, reference,
            Dispatch(accessor, open, false), write);
    }

    internal static (Type Open, MethodInfo Accessor) SelectedEventAccessor(ReferenceMetadataIndex refs, TypeNode declaringOwner,
        bool isStatic, string key)
    {
        if (declaringOwner is not TypeNode.Fqn owner)
            throw new InvalidOperationException("bir2cir: selected CLR event has no nominal declaring application");
        var selected = ResolveOwnerType(owner, refs);
        return (selected, ClrDeclarationMatching.MethodForNativeKey(refs, selected, 0, !isStatic, key, declaredOnly: true));
    }

    static NativeStorageSelection SelectNativeEventStorage(IReadOnlySet<string> bindingLocalTypes, ReferenceMetadataIndex bindingReferences,
        TypeNode owner, string name, bool isStatic, bool add, TypeNode selectedOwner, string key)
    {
        if (owner is not TypeNode.Fqn ownerFqn)
            throw new InvalidOperationException($"bir2cir: clrEvent owner is not a .NET FQN slot ({TypeNode.ToJson(owner)})");
        if (ownerFqn.DeclarationAssembly == null && bindingLocalTypes.Contains(ownerFqn.Name))
            throw new InvalidOperationException($"bir2cir: local clrEvent '{ownerFqn.Name}' reached final member resolution without an exact accessor binding");
        var open = ResolveOwnerType(ownerFqn, refs: bindingReferences) ?? throw new InvalidOperationException(
            $"bir2cir: clrEvent owner '{ownerFqn.Name}' does not resolve to a .NET type");
        if (key != null)
        {
            var (declaring, method) = SelectedEventAccessor(bindingReferences, selectedOwner, isStatic, key);
            // The receiver's existential ABI may use another MethodDef. It
            // implements the selected declaration, not an EventDef with the
            // same name on the erased receiver.
            if (bindingReferences.IsExistentialPhysicalOwner(ownerFqn))
            {
                if (!bindingReferences.TryProjectedMethodSlot(ownerFqn, method, out var slotOwner, out var slot))
                    throw new InvalidOperationException($"bir2cir: selected event accessor has no projection on '{ownerFqn.Name}'");
                var projected = ClrMemberReferences.MemberRefOf(bindingReferences, bindingLocalTypes, slot,
                    MemberRefNode.Kinds.EventAccessor, slot.DeclaringType, slotOwner.Args);
                return new(ExactDeclaringOwner(projected), null, projected.Name, projected, Dispatch(slot, open, false), Write: true);
            }
            var exact = ClrMemberReferences.MemberRefOf(bindingReferences, bindingLocalTypes, method,
                MemberRefNode.Kinds.EventAccessor, declaring, ((TypeNode.Fqn)selectedOwner).Args);
            return new(NativeAccessorReceiver(open, method, ownerFqn, exact), null, exact.Name, exact,
                isStatic ? null : Dispatch(method, open, false), Write: true);
        }
        var flags = BindingFlags.Public | BindingFlags.FlattenHierarchy | (isStatic ? BindingFlags.Static : BindingFlags.Instance);
        var accessor = FindEventAccessor(open, name, add, flags) ?? throw new InvalidOperationException(
            $"bir2cir: no event '{name}' on .NET type '{open}' (clrEvent{(add ? "Add" : "Remove")})");
        var reference = ClrMemberReferences.MemberRefOf(bindingReferences, bindingLocalTypes, accessor, MemberRefNode.Kinds.EventAccessor, open, ownerFqn.Args);
        return new(NativeAccessorReceiver(open, accessor, ownerFqn, reference), null, reference.Name, reference,
            isStatic ? null : Dispatch(accessor, open, false), Write: true);
    }

    // UnsafeAccessor binds a field on its declaring TypeDef, unlike ordinary inherited
    // field lookup. Reuse the exact MemberRef projection, including constructed bases.
    internal static MemberRefNode ResolveFieldForUnsafeAccessor(IReadOnlySet<string> bindingLocalTypes, ReferenceMetadataIndex refs,
        TypeNode.Fqn owner, string name, bool isStatic, out BirTypeParameter[] ownerParameters, out bool isPublic,
        string publishedId = null)
    {
        ownerParameters = null;
        var selected = SelectUnsafeAccessorField(bindingLocalTypes, refs, owner, name, isStatic, publishedId);
        isPublic = selected?.IsPublic ?? false;
        if (selected == null) return null;
        ownerParameters = selected.DeclaringType.GetGenericArguments()
            .Select(ReferenceMetadataReader.GenericParamSourceDeclaration).ToArray();
        return selected.Reference;
    }

    sealed record UnsafeFieldSelection(MemberRefNode Reference, Type DeclaringType, bool IsPublic);
    static UnsafeFieldSelection SelectUnsafeAccessorField(IReadOnlySet<string> bindingLocalTypes, ReferenceMetadataIndex refs,
        TypeNode.Fqn owner, string name, bool isStatic, string publishedId = null)
    {
        var open = ResolveOwnerType(owner, refs: refs);
        if (open == null) return null;
        var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.FlattenHierarchy
            | (isStatic ? BindingFlags.Static : BindingFlags.Instance);
        var field = (publishedId == null ? open.GetField(name, flags) : refs.ReadPublishedField(open, publishedId, isStatic))
            ?? throw new InvalidOperationException($"UnsafeAccessor field '{owner.Name}.{name}' has no referenced FieldDef");
        var declaration = ClrMemberReferences.OpenFieldDeclarationOf(field);
        return new(ClrMemberReferences.FieldRefOf(refs, bindingLocalTypes, field, open, owner.Args), declaration.DeclaringType, declaration.IsPublic);
    }

    // ---- property get / set --------------------------------------------------------------------


    // Early nullable-slot coercion must inspect the same declaration that final physical binding will select.
    // In particular, interface slots cannot take precedence over a visible field in the class hierarchy.
    internal static Type PropertySlotType(Type owner, string name, bool write, bool isStatic)
    {
        var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.FlattenHierarchy |
            (isStatic ? BindingFlags.Static : BindingFlags.Instance);
        var accessor = FindPropAccessor(owner, name, write, flags);
        if (accessor != null)
            return write ? accessor.GetParameters()[^1].ParameterType : accessor.ReturnType;
        return FindFieldMember(owner, name, flags)?.FieldType;
    }

    // The property accessor MethodInfo for `name`: a real .NET PropertyDef's authoritative MethodSemantics accessor
    // (GetProperty walks base CLASSES for a class owner). Reflection does not expose an explicitly
    // implemented property on its class under the interface name, nor does interface GetProperty traverse base
    // interfaces, so both probes fall back to the implemented/base-interface walk (mirrors S2 Candidates). null when
    // the name is not an accessor (a public field, or absent).
    static MethodInfo FindPropAccessor(Type open, string name, bool write, BindingFlags flags)
    {
        MethodInfo Accessor(Type type, bool declaredOnly)
        {
            try
            {
                var property = type.GetProperty(name,
                    declaredOnly ? flags | BindingFlags.DeclaredOnly : flags);
                var method = write
                    ? property?.GetSetMethod(nonPublic: true)
                    : property?.GetGetMethod(nonPublic: true);
                return method != null && IsPublicOrProtected(method) ? method : null;
            }
            catch { return null; }
        }

        // Kotlin sees projected fields and CLR properties in the same member namespace. Resolve each class level
        // before advancing to its base: a visible field hides an inherited property (and an explicit interface
        // property), just as a nearer property hides a base field. An inaccessible backing field is not a candidate.
        for (var current = open; current != null; current = current.BaseType)
        {
            var own = Accessor(current, declaredOnly: true);
            if (own != null) return own;
            if (FindFieldMember(current, name, flags | BindingFlags.DeclaredOnly) != null) return null;
        }
        // Reflection does not inherit PropertyInfo across interface edges. Only use those slots after exhausting
        // the visible class declarations, retaining the exact MethodSemantics accessor rather than its spelling.
        if ((flags & BindingFlags.Instance) == 0) return null;
        try
        {
            var hits = ClrDeclarationMatching.MostDerived(ClrDeclarationMatching.SafeInterfaces(open).Select(type => Accessor(type, declaredOnly: true))
                .Where(method => method != null)
                .GroupBy(method => (method.Module, method.MetadataToken)).Select(group => group.First()).ToList());
            return hits.Count == 0 ? null : UniqueAccessor(hits, open, name);
        }
        catch { return null; }
    }

    // Find the UNIQUE method named `accName` with `argc` params on the owner (own members incl. inherited class members),
    // else on its implemented/base interfaces (class GetMethods hides private explicit MethodImpl bodies under their
    // qualified CLR names; interface GetMethods excludes base-interface slots). Most-derived-declaring-type wins
    // (shared MostDerived), matching S2's Candidates. A >1 survivor set is AMBIGUOUS -> hard error (never a first-pick,
    // the pass charter). null when absent.
    static MethodInfo FindAccessorMethod(Type open, string accName, int argc, BindingFlags flags)
    {
        MethodInfo[] Named(Type t)
        {
            try
            {
                return t.GetMethods(flags).Where(m =>
            m.Name == accName && m.GetParameters().Length == argc && IsPublicOrProtected(m)).ToArray();
            }
            catch { return Array.Empty<MethodInfo>(); }
        }
        var own = ClrDeclarationMatching.MostDerived(Named(open).ToList());
        if (own.Count > 0) return UniqueAccessor(own, open, accName);
        if ((flags & BindingFlags.Instance) == 0) return null;
        var baseHits = ClrDeclarationMatching.MostDerived(ClrDeclarationMatching.SafeInterfaces(open).SelectMany(Named).GroupBy(m => (m.Module, m.MetadataToken)).Select(g => g.First()).ToList());
        return baseHits.Count > 0 ? UniqueAccessor(baseHits, open, accName) : null;
    }

    static MethodInfo UniqueAccessor(List<MethodInfo> hits, Type open, string accName)
    {
        if (hits.Count == 1) return hits[0];
        throw new InvalidOperationException($"bir2cir: accessor '{accName}' on '{open}' is AMBIGUOUS — {hits.Count} members match (malformed): {string.Join("; ", hits.Select(m => m.ToString()))}");
    }

    // A public property surfaced as a FIELD (a .NET public/static/const field, or a Kotlin backing-field property).
    // GetField walks base classes. null when absent.
    static FieldInfo FindFieldMember(Type open, string name, BindingFlags flags)
    {
        try
        {
            var field = open.GetField(name, flags);
            return field != null && (field.IsPublic || field.IsFamily || field.IsFamilyOrAssembly) ? field : null;
        }
        catch { return null; }
    }

    internal static bool IsPublicOrProtected(MethodBase method) =>
        method.IsPublic || method.IsFamily || method.IsFamilyOrAssembly;

    // An interface receiver can use its selected base-interface view. Class
    // and value receivers keep their own dispatch shape; they may need an
    // address or constrained call even when the accessor lives elsewhere.
    static TypeNode.Fqn NativeAccessorReceiver(Type open, MethodInfo accessor, TypeNode.Fqn receiver, MemberRefNode reference) =>
        open.IsInterface && ClrDeclarationMatching.SafeDef(accessor.DeclaringType) != ClrDeclarationMatching.SafeDef(open)
            ? ExactDeclaringOwner(reference)
            : receiver;

    // ---- events --------------------------------------------------------------------------------


    // The authoritative add/remove accessor for `name`: own (including inherited class events), else the implemented
    // or base interfaces. A class's private explicit MethodImpl body is intentionally not surfaced as an EventInfo,
    // but its public interface declaration is the callable slot; resolving that declaration makes a subscription call
    // the existing body instead of inventing a second event store. Reflection also excludes base-interface EventInfo
    // rows, so class and interface owners share this fallback. Own declarations win; a surviving interface collision
    // is a hard ambiguity, never a first-pick.
    static MethodInfo FindEventAccessor(Type open, string name, bool add, BindingFlags flags, bool allowNonPublic = false)
    {
        MethodInfo Accessor(Type type, bool declaredOnly)
        {
            try
            {
                var ev = type.GetEvent(name,
                    declaredOnly ? flags | BindingFlags.DeclaredOnly : flags);
                var method = add
                    ? ev?.GetAddMethod(nonPublic: true)
                    : ev?.GetRemoveMethod(nonPublic: true);
                return method != null && (allowNonPublic || IsPublicOrProtected(method)) ? method : null;
            }
            catch { return null; }
        }

        var own = Accessor(open, declaredOnly: false);
        if (own != null) return own;
        if ((flags & BindingFlags.Instance) == 0) return null;
        List<MethodInfo> hits;
        try
        {
            hits = ClrDeclarationMatching.MostDerived(ClrDeclarationMatching.SafeInterfaces(open).Select(type => Accessor(type, declaredOnly: true))
                .Where(method => method != null)
                .GroupBy(method => (method.Module, method.MetadataToken)).Select(group => group.First()).ToList());
        }
        catch { return null; }
        return hits.Count == 0 ? null : UniqueAccessor(hits, open, (add ? "add_" : "remove_") + name);
    }

    // Retained event callbacks are physical callers outside the source declaration's lexical family. Resolve a
    // restricted referenced accessor through Event/MethodSemantics, then use the ordinary member-call path before
    // UnsafeAccessorLowering. No target is widened and ilemit need not infer visibility or event semantics.
    sealed record RestrictedEventDispatch(MemberRefNode Reference, bool Virtual, string Visibility);
    static RestrictedEventDispatch RestrictedEventPlan(ReferenceMetadataIndex refs, TypeNode.Fqn owner,
        string name, bool add, bool isStatic, TypeNode selectedOwner, string key)
    {
        Type declaration;
        MethodInfo accessor;
        if (key != null)
            (declaration, accessor) = SelectedEventAccessor(refs, selectedOwner, isStatic, key);
        else
        {
            declaration = ResolveOwnerType(owner, refs);
            if (declaration == null) return null;
            var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.FlattenHierarchy
                | (isStatic ? BindingFlags.Static : BindingFlags.Instance);
            accessor = FindEventAccessor(declaration, name, add, flags, allowNonPublic: true);
        }
        if (accessor == null || !(accessor.IsPrivate || accessor.IsFamily || accessor.IsFamilyOrAssembly || accessor.IsAssembly)) return null;
        var reference = ClrMemberReferences.MemberRefOf(refs, null, accessor, MemberRefNode.Kinds.EventAccessor,
            declaration, key != null ? ((TypeNode.Fqn)selectedOwner).Args : owner.Args);
        return new(reference, accessor.IsVirtual,
            accessor.IsPrivate ? "private" : accessor.IsAssembly ? "internal" : "protected");
    }

    internal static BirGraphValue RestrictedEventCall(BirEventAdd node, ReferenceMetadataIndex refs)
        => RestrictedEventSourceCall(refs, node.Type.OrDefault(), node.Event.OrDefault(), true,
            node.Static.OrDefault(), node.Recv.OrDefault(), node.Handler.OrDefault(), node.NativeDeclaringOwner.OrDefault(), node.NativeMethodKey.OrDefault());
    internal static BirGraphValue RestrictedEventCall(BirEventRemove node, ReferenceMetadataIndex refs)
        => RestrictedEventSourceCall(refs, node.Type.OrDefault(), node.Event.OrDefault(), false,
            node.Static.OrDefault(), node.Recv.OrDefault(), node.Handler.OrDefault(), node.NativeDeclaringOwner.OrDefault(), node.NativeMethodKey.OrDefault());
    static BirGraphValue RestrictedEventSourceCall(ReferenceMetadataIndex refs, TypeNode type, string name,
        bool add, bool isStatic, IBirExpression receiver, IBirExpression handler, TypeNode selectedOwner, string key)
    {
        if (type is not TypeNode.Fqn owner) return null;
        var plan = RestrictedEventPlan(refs, owner, name, add, isStatic, selectedOwner, key);
        if (plan == null) return null;
        var reference = plan.Reference;
        var declaring = ExactDeclaringOwner(reference);
        var signature = reference.ParameterTypes.Select(type => SupertypeGraph.SubstOwnerTvs(
            SignatureValueTypes.Of(type), declaring.Args ?? Array.Empty<TypeNode>())).ToArray();
        if (isStatic) return new BirCallStatic { OwnerType = declaring, Method = reference.Name,
            MemberRef = BirMemberReference.FromPhysical(reference), DotktDeclarationIdentityBound = true, Sig = signature,
            Args = new[] { handler }, Virtual = plan.Virtual,
            Ret = new TypeNode.Fqn("void"), Sty = new TypeNode.Fqn("void"), MemberVisibility = plan.Visibility };
        return new BirCallInstance { OwnerType = declaring, Method = reference.Name,
            MemberRef = BirMemberReference.FromPhysical(reference), DotktDeclarationIdentityBound = true, Sig = signature,
            Recv = OptionalField<IBirExpression>.Of(receiver), Args = new[] { handler },
            Virtual = plan.Virtual, Ret = new TypeNode.Fqn("void"), Sty = new TypeNode.Fqn("void"), MemberVisibility = plan.Visibility };
    }

}
