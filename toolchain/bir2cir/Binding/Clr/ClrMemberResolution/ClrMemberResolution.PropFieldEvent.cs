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

    // Direct and projected storage are two stages of one link, not two
    // competing sources of the property's representation.
    internal static BirMemberReference SelectedPropertyStorage(
        OptionalField<BirMemberReference> direct, OptionalField<BirMemberReference> projected)
    {
        if (direct.HasValue && projected.HasValue)
            throw new InvalidOperationException("bir2cir: property operand has multiple selected storage references");
        return direct.OrDefault() ?? projected.OrDefault();
    }

    internal static TypeNode SelectedStorageValueType(BirMemberReference selected, bool write) => write
        ? NativeStorageWrittenSlot(selected.Kind.Value, selected.ReturnType.Value,
            selected.ParameterTypes.OrEmpty(), selected.DeclaringType.Value)
        : SupertypeGraph.SubstOwnerTvs(SignatureValueTypes.Of(selected.ReturnType.Value),
            ((TypeNode.Fqn)selected.DeclaringType.Value).Args ?? []);

    static NativeStorageSelection SelectNativePropertyStorage(IReadOnlySet<string> bindingLocalTypes, ReferenceMetadataIndex bindingReferences, TypeNode owner, string name,
        bool write, bool isStatic, bool superCall, TypeNode.Fqn superQualifier = null)
    {
        if (owner is not TypeNode.Fqn ownerFqn)
            throw new InvalidOperationException($"bir2cir: clrProp{(write ? "Set" : "Get")} owner is not a .NET FQN slot ({TypeNode.ToJson(owner)})");
        var open = ResolveOwnerType(ownerFqn, refs: bindingReferences) ?? throw new InvalidOperationException(
            $"bir2cir: clrProp{(write ? "Set" : "Get")} owner '{ownerFqn.Name}' does not resolve to a .NET type");
        var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.FlattenHierarchy
            | (isStatic ? BindingFlags.Static : BindingFlags.Instance);
        if (FindPropAccessor(open, name, write, flags) is { } accessor)
            return SelectNativePropertyAccessor(bindingReferences, bindingLocalTypes, open, ownerFqn, accessor,
                write, superCall, superQualifier);
        if (FindFieldMember(open, name, flags) is { } field)
            return new(ownerFqn, "field", null, ClrMemberReferences.FieldRefOf(bindingReferences, bindingLocalTypes, field, open, ownerFqn.Args), null, write);
        throw new InvalidOperationException($"bir2cir: no readable/writable property, accessor method, or field '{name}' on .NET type '{open}' (clrProp{(write ? "Set" : "Get")})");
    }

    internal static void LinkSelectedNativeProperty(ReferenceMetadataIndex refs, BirGraphValue node,
        TypeNode.Fqn declaringOwner, MethodInfo accessor, TypeNode.Fqn superQualifier = null)
    {
        bool superCall = node is BirPropertyGet read ? read.Super.OrDefault() : ((BirPropertySet)node).Super.OrDefault();
        var selected = SelectNativePropertyAccessor(refs, null, accessor.DeclaringType, declaringOwner, accessor,
            node is BirPropertySet, superCall, superQualifier);
        if (node is BirPropertyGet getter) WriteNativeStorage(getter, selected);
        else WriteNativeStorage((BirPropertySet)node, selected);
    }

    static NativeStorageSelection SelectNativePropertyAccessor(ReferenceMetadataIndex refs, IReadOnlySet<string> localTypes,
        Type open, TypeNode.Fqn owner, MethodInfo accessor, bool write, bool superCall, TypeNode.Fqn superQualifier)
    {
        var reference = ClrMemberReferences.MemberRefOf(refs, localTypes, accessor,
            MemberRefNode.Kinds.PropertyAccessor, open, owner.Args);
        var receiver = NativeAccessorReceiver(open, accessor, owner, reference);
        // A virtual get/set can name its original slot: callvirt enters the override.
        // Super needs the actual body in that slot at the qualified class, not a
        // new property lookup there (which can hit a hidden member).
        if (superCall && superQualifier != null && accessor.IsVirtual && !accessor.DeclaringType.IsInterface
            && PhysicalBindingSignature(refs, [superQualifier], currentFrames: true)[0] is TypeNode.Fqn qualified
            && ResolveOwnerType(qualified, refs) is { IsInterface: false } start)
        {
            var slot = PropertySlot(refs, accessor, ExactDeclaringOwner(reference));
            var body = refs.NativeClassSuperBody(slot, refs.MetadataInterfaceRoot(start, qualified.Args ?? []));
            if (!IsPublicOrProtected(body.Method))
                throw new InvalidOperationException($"Cannot call inaccessible CLR super accessor '{body.Method}' nonvirtually");
            accessor = body.Method;
            open = body.Owner.Definition;
            reference = ClrMemberReferences.MemberRefOf(refs, localTypes, accessor,
                MemberRefNode.Kinds.PropertyAccessor, open, body.Owner.Owner.Args);
            receiver = ExactDeclaringOwner(reference);
        }
        return new(receiver, "accessor", reference.Name, reference,
            accessor.IsStatic ? null : Dispatch(accessor, open, superCall), write);
    }

    // Carrier views match the selected accessor and its closed declaring application. A bound
    // field is not an accessor and a mapped-but-unbound CLR property has no selected MethodDef yet.
    internal static ReferenceMetadataIndex.MetadataMethodSlot? SelectedPropertySlot(ReferenceMetadataIndex refs,
        BirMemberReference reference)
    {
        if (reference?.Kind.OrDefault() != MemberRefNode.Kinds.PropertyAccessor) return null;
        var accessor = refs.ResolveSelectedMethod(reference) ?? throw new InvalidOperationException(
            $"bir2cir: linked property accessor '{reference.Name.OrDefault()}' has no selected MethodDef");
        return PropertySlot(refs, accessor, ExactDeclaringOwner(reference));
    }

    internal static ReferenceMetadataIndex.MetadataMethodSlot SelectedPropertyOverrideSlot(
        ReferenceMetadataIndex refs, BirOverride edge)
    {
        var owner = (TypeNode.Fqn)edge.Owner.Value;
        var definition = refs.ResolveSelectedType(owner);
        var accessor = refs.SelectedNativePropertyAccessor(definition, edge.Kind.Value == "setter" ? "set" : "get",
            edge.NativeMethodKey.Value, out _);
        var application = (TypeNode.Fqn)PhysicalBindingSignature(refs, new TypeNode[] { owner }, currentFrames: true)[0];
        return PropertySlot(refs, accessor, application);
    }

    static ReferenceMetadataIndex.MetadataMethodSlot PropertySlot(ReferenceMetadataIndex refs,
        MethodInfo accessor, TypeNode.Fqn application) => new(
            refs.MetadataInterfaceRoot(ClrDeclarationMatching.SafeDef(accessor.DeclaringType), application.Args ?? []), accessor);

    internal static (Type Open, MethodInfo Accessor) SelectedEventAccessor(ReferenceMetadataIndex refs, TypeNode declaringOwner,
        bool isStatic, string key)
    {
        if (declaringOwner is not TypeNode.Fqn owner)
            throw new InvalidOperationException("bir2cir: selected CLR event has no nominal declaring application");
        var selected = ResolveOwnerType(owner, refs);
        return (selected, ClrDeclarationMatching.MethodForNativeKey(refs, selected, 0, !isStatic, key, declaredOnly: true));
    }

    static (Type Open, MethodInfo Accessor) SelectedReferencedEventAccessor(ReferenceMetadataIndex refs, TypeNode owner,
        bool isStatic, string key, string eventId, string role)
    {
        if (key != null && eventId == null) return SelectedEventAccessor(refs, owner, isStatic, key);
        if (key == null && eventId != null && owner is TypeNode.Fqn { KotlinAssembly: not null } publisher)
        {
            var method = refs.SelectedEventAccessor(publisher, eventId, role);
            if (method.IsStatic != isStatic)
                throw new InvalidOperationException($"bir2cir: the published event accessor '{method}' has the wrong dispatch kind");
            return (method.DeclaringType, method);
        }
        throw new InvalidOperationException("bir2cir: referenced event requires exactly one selected accessor");
    }

    static NativeStorageSelection SelectNativeEventStorage(IReadOnlySet<string> bindingLocalTypes, ReferenceMetadataIndex bindingReferences,
        TypeNode owner, string name, bool isStatic, TypeNode selectedOwner, string key, string eventId, string role)
    {
        if (owner is not TypeNode.Fqn ownerFqn)
            throw new InvalidOperationException($"bir2cir: clrEvent owner is not a .NET FQN slot ({TypeNode.ToJson(owner)})");
        if (key == null && eventId == null)
            throw new InvalidOperationException($"bir2cir: event '{ownerFqn.Name}.{name}' reached final member resolution without a selected accessor");
        var (declaring, method) = SelectedReferencedEventAccessor(bindingReferences, selectedOwner, isStatic, key, eventId, role);
        var open = ResolveOwnerType(ownerFqn, refs: bindingReferences) ?? throw new InvalidOperationException(
            $"bir2cir: clrEvent owner '{ownerFqn.Name}' does not resolve to a .NET type");
        // An existential receiver may dispatch through a different MethodDef.
        // Its slot implements the selected declaration, not a same-name event.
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

    // UnsafeAccessor binds a field on its declaring TypeDef, unlike ordinary inherited
    // field lookup. Reuse the exact MemberRef projection, including constructed bases.
    internal static MemberRefNode ResolveFieldForUnsafeAccessor(ReferenceMetadataIndex refs,
        TypeNode.Fqn owner, string publishedId, bool isStatic, out BirTypeParameter[] ownerParameters, out bool memberAccessible)
    {
        var open = refs.ResolveSelectedType(owner);
        var field = refs.ReadPublishedField(open, publishedId, isStatic);
        var declaration = ClrMemberReferences.OpenFieldDeclarationOf(field);
        ownerParameters = declaration.DeclaringType.GetGenericArguments()
            .Select(parameter => ReferenceMetadataReader.GenericParamSourceDeclaration(parameter, refs)).ToArray();
        memberAccessible = declaration.IsPublic || declaration.IsAssembly && refs.GrantsInternals(declaration.Module.Assembly);
        return ClrMemberReferences.FieldRefOf(refs, null, field, open, owner.Args);
    }

    // ---- property get / set --------------------------------------------------------------------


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

    // Retained event callbacks are physical callers outside the source declaration's lexical family. Resolve a
    // restricted referenced accessor through Event/MethodSemantics, then use the ordinary member-call path before
    // UnsafeAccessorLowering. No target is widened and ilemit need not infer visibility or event semantics.
    internal static BirGraphValue RestrictedEventCall(BirEventAdd node, ReferenceMetadataIndex refs,
        Func<Type, bool> needsTypeAccess = null)
        => RestrictedEventSourceCall(refs, node.Type.OrDefault(),
            node.Static.OrDefault(), node.Recv.OrDefault(), node.Handler.OrDefault(), node.NativeDeclaringOwner.OrDefault(),
            node.NativeMethodKey.OrDefault(), node.EventDeclarationId.OrDefault(), "add", node.MemberVisibility.OrDefault(), needsTypeAccess);
    internal static BirGraphValue RestrictedEventCall(BirEventRemove node, ReferenceMetadataIndex refs,
        Func<Type, bool> needsTypeAccess = null)
        => RestrictedEventSourceCall(refs, node.Type.OrDefault(),
            node.Static.OrDefault(), node.Recv.OrDefault(), node.Handler.OrDefault(), node.NativeDeclaringOwner.OrDefault(),
            node.NativeMethodKey.OrDefault(), node.EventDeclarationId.OrDefault(), "remove", node.MemberVisibility.OrDefault(), needsTypeAccess);
    static BirGraphValue RestrictedEventSourceCall(ReferenceMetadataIndex refs, TypeNode receiverType, bool isStatic,
        IBirExpression receiver, IBirExpression handler, TypeNode selectedOwner, string key, string eventId, string role,
        string sourceVisibility, Func<Type, bool> needsTypeAccess)
    {
        if (eventId == null && key == null) return null;
        var restrictedMember = sourceVisibility is "private" or "protected" or "internal";
        // Keep normally projected native events in their existing binder. A
        // referenced Kotlin event may carry either a MethodDef key or an event ID.
        if (!restrictedMember && (selectedOwner is not TypeNode.Fqn { DeclarationAssembly: not null } owner
            || refs.FindSelectedType(owner) is not { } selected
            || refs.DescribeTypeDef(selected) is not { KotlinAbi: true, ClrAlias: null })) return null;
        // The selected carrier slot is the public dispatch interface. Do not
        // bridge access to the protected declaration on an erased class
        // application: that application need not describe the actual receiver.
        if (receiverType is TypeNode.Fqn carrier && refs.IsExistentialPhysicalOwner(carrier)) return null;
        var (declaration, accessor) = SelectedReferencedEventAccessor(refs, selectedOwner, isStatic, key, eventId, role);
        var visibility = accessor.IsPrivate ? "private"
            : accessor.IsAssembly && !refs.GrantsInternals(accessor.Module.Assembly) ? "internal"
            : accessor.IsFamily || accessor.IsFamilyOrAssembly ? "protected" : null;
        if (!(restrictedMember && visibility != null) && needsTypeAccess?.Invoke(accessor.DeclaringType) != true) return null;
        var reference = ClrMemberReferences.MemberRefOf(refs, null, accessor, MemberRefNode.Kinds.EventAccessor,
            declaration, ((TypeNode.Fqn)selectedOwner).Args);
        var declaring = ExactDeclaringOwner(reference);
        var signature = reference.ParameterTypes.Select(type => SupertypeGraph.SubstOwnerTvs(
            SignatureValueTypes.Of(type), declaring.Args ?? Array.Empty<TypeNode>())).ToArray();
        if (isStatic) return new BirCallStatic {
            Target = BirStaticTarget.Lowered(ownerType: declaring).Bound(BirMemberReference.FromPhysical(reference)),
            Method = reference.Name,
            Sig = signature,
            Args = new[] { handler }, Virtual = accessor.IsVirtual,
            Ret = new TypeNode.Fqn("void"), Sty = new TypeNode.Fqn("void"), MemberVisibility = visibility };
        return SelectedPhysicalInstanceCall(reference, receiver, [handler], new TypeNode.Fqn("void")) with {
            Sig = signature, Virtual = accessor.IsVirtual, Sty = new TypeNode.Fqn("void"), MemberVisibility = visibility,
        };
    }

}
