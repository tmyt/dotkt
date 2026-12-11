using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// The resolved CLR carry for the property-accessor, field and event axes (clrPropGet/clrPropSet, an external
// field read, clrEventAdd/clrEventRemove). Each access arrives carrying the member its producer selected: a property
// access its accessor's native key and declaring TypeDef, a field its FieldDef, an event its accessor key or published
// declaration. This pass decodes that selection on the access's owner and authors the exact scalar memberRef plus
// dispatch; ilemit consumes those facts one-to-one. No member kind, accessor or field is found by name here.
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
            var method = refs.ReadPublishedMethodDefinition(publisher, ClrEventImplBinding.EventAccessorIdentity(eventId, role));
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
        TypeNode.Fqn owner, string publishedId, bool isStatic, out BirTypeParameter[] ownerParameters, out bool isPublic)
    {
        var open = refs.ResolveSelectedType(owner);
        var field = refs.ReadPublishedField(open, publishedId, isStatic);
        var declaration = ClrMemberReferences.OpenFieldDeclarationOf(field);
        ownerParameters = declaration.DeclaringType.GetGenericArguments()
            .Select(ReferenceMetadataReader.GenericParamSourceDeclaration).ToArray();
        isPublic = declaration.IsPublic;
        return ClrMemberReferences.FieldRefOf(refs, null, field, open, owner.Args);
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
    sealed record RestrictedEventDispatch(MemberRefNode Reference, bool Virtual, string Visibility);
    static RestrictedEventDispatch RestrictedEventPlan(ReferenceMetadataIndex refs, bool isStatic, TypeNode selectedOwner,
        string key, string eventId, string role)
    {
        if (key == null && eventId == null) return null;
        var (declaration, accessor) = SelectedReferencedEventAccessor(refs, selectedOwner, isStatic, key, eventId, role);
        if (!(accessor.IsPrivate || accessor.IsFamily || accessor.IsFamilyOrAssembly || accessor.IsAssembly)) return null;
        var reference = ClrMemberReferences.MemberRefOf(refs, null, accessor, MemberRefNode.Kinds.EventAccessor,
            declaration, ((TypeNode.Fqn)selectedOwner).Args);
        return new(reference, accessor.IsVirtual,
            accessor.IsPrivate ? "private" : accessor.IsAssembly ? "internal" : "protected");
    }

    internal static BirGraphValue RestrictedEventCall(BirEventAdd node, ReferenceMetadataIndex refs)
        => RestrictedEventSourceCall(refs, node.Type.OrDefault(),
            node.Static.OrDefault(), node.Recv.OrDefault(), node.Handler.OrDefault(), node.NativeDeclaringOwner.OrDefault(),
            node.NativeMethodKey.OrDefault(), node.EventDeclarationId.OrDefault(), "add");
    internal static BirGraphValue RestrictedEventCall(BirEventRemove node, ReferenceMetadataIndex refs)
        => RestrictedEventSourceCall(refs, node.Type.OrDefault(),
            node.Static.OrDefault(), node.Recv.OrDefault(), node.Handler.OrDefault(), node.NativeDeclaringOwner.OrDefault(),
            node.NativeMethodKey.OrDefault(), node.EventDeclarationId.OrDefault(), "remove");
    static BirGraphValue RestrictedEventSourceCall(ReferenceMetadataIndex refs, TypeNode receiverType, bool isStatic,
        IBirExpression receiver, IBirExpression handler, TypeNode selectedOwner, string key, string eventId, string role)
    {
        // The selected carrier slot is the public dispatch interface. Do not
        // bridge access to the protected declaration on an erased class
        // application: that application need not describe the actual receiver.
        if (receiverType is TypeNode.Fqn carrier && refs.IsExistentialPhysicalOwner(carrier)) return null;
        var plan = RestrictedEventPlan(refs, isStatic, selectedOwner, key, eventId, role);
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
