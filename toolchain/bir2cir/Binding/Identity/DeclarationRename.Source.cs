using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class DeclarationRename
{
    // Run after alias helper placement and exact referenced declaration binding,
    // before member-call substitution. Names change on the same owning records;
    // source IDs and the authored override closure remain declaration authority.
    internal static void Apply(BirFileDeclaration root, ReferenceMetadataIndex refs, bool implementsReferenceSurface = false)
    {
        Walk(root, false);

        void Walk(BirGraphValue node, bool inInterface)
        {
            if (node == null || node is IBirExecutablePayload) return;
            if (node is IBirTypeDeclaration type && type.Kind.HasValue)
                inInterface = type.Kind.Value == "interface";
            switch (node)
            {
                case BirCallInstance call when call.Overrides.HasValue:
                    // A semantic property call keeps its exact association for
                    // the later property/MethodImpl binder, never a CLR name guess.
                    if (!KotlinPropertyAccessors.TryCallIdentity(call.PropertyName.OrDefault(), call.PropertyAccessor.OrDefault(),
                            call.Method.OrDefault(), call.Prop.OrDefault(), out _, out _)
                        && MemberCallSubstitution.SelectedInheritedAliasIntrinsic(call, refs) == null
                        && ResolveSlot(call, refs) is { } callSlot && !IsRule3Alias(call, refs))
                        call.Method = callSlot;
                    break;
                case BirFunctionDeclaration method when method.Overrides.HasValue && method.Name.IsPresent:
                    var property = KotlinPropertyAccessors.TryIdentity(method, out _, out _);
                    if (ResolveSlot(method, refs) is not { } slot) break;
                    if (!property)
                    {
                        if (method.Name.HasValue && method.Name.Value != slot)
                        {
                            if (!method.KotlinSourceMember.HasValue) method.KotlinSourceMember = method.Name;
                            RoundtripMetadata.AddSourceMethodIdentity(method, method.Name.Value);
                        }
                        method.Name = slot;
                    }
                    // Interface declarations retain their frontend override
                    // flags; implementing an interface is not overriding a CLR
                    // class slot. Only classes need the physical adjustment.
                    if (!inInterface)
                    {
                        var nativeSlot = ResolveNetClassSlot(Overrides(method.Overrides.Value), Callable(method), refs);
                        if (property)
                        {
                            // The runtime stdlib implements its reference twin. Its published
                            // virtual is a class slot too, even when its body implements an
                            // aliased native interface whose accessor has another name.
                            var declared = implementsReferenceSurface
                                && refs.TryDeclarationSignatureSlot(method.DeclarationId.OrDefault(), out var published,
                                    requireOverridable: true) && !published.IsInterface ? published.Name : null;
                            var inherited = method.Overrides.Value
                                .Select(edge => refs.TryDeclarationSignatureSlot(edge.DeclarationId.OrDefault(),
                                    out var target, requireOverridable: true) && !target.IsInterface ? target.Name : null)
                                .FirstOrDefault(name => name != null);
                            method.Name = method.SelectedClrAccessorName = nativeSlot?.Accessor ?? declared ?? inherited ?? slot;
                        }
                        if (nativeSlot == null && method.Vis.IsPresent && !method.Overrides.Value.Any(edge =>
                                edge.Kind.OrDefault() == "method" && edge.NativeMethodKey.HasValue
                                && edge.Owner.OrDefault() is TypeNode.Fqn nativeOwner
                                && refs.ResolveNetType(nativeOwner) is { IsClass: true })) method.Vis = "public";
                        // A virtual class accessor needs the exact base operand
                        // for MethodImpl binding, not implicit interface naming.
                        if (nativeSlot is { } target)
                        {
                            if (method.Override.IsPresent) method.Override = true;
                            if (!method.PendingOverrideOwner.HasValue) method.PendingOverrideOwner = target.Owner;
                            if (!method.PendingOverrideReturn.HasValue) method.PendingOverrideReturn = target.Return;
                            if (method.PendingOverrideMember.HasValue && method.PendingOverrideMember.Value != target.Accessor)
                                throw new InvalidOperationException(
                                    $"conflicting CLR base accessor slots '{method.PendingOverrideMember.Value}' and '{target.Accessor}'");
                            method.PendingOverrideMember = target.Accessor;
                            if (target.Method is { } selected)
                                method.PendingOverrideNativeKey = refs.NativeMethodKeyOf(selected);
                        }
                    }
                    break;
            }
            // Property rows have kotlinAccessors, inherited implementation facts
            // have no Name, and event reads carry property markers but no callable
            // signature. None owns an additional rename in the current vocabulary.
            node.VisitChildren(child => Walk(child, inInterface));
        }
    }

    static bool IsRule3Alias(BirCallInstance call, ReferenceMetadataIndex refs)
    {
        // Match the rule-3 authority exactly: the call's selected declaration, not
        // another overload of its spelling. An aliased interface must not suppress
        // the physical CLR slot rename.
        var owner = (call.OwnerType.OrDefault() as TypeNode.Fqn)?.Name;
        var member = call.Method.OrDefault();
        return owner != null && member != null
            && refs.TryResolveClrOwner(owner, out _, out var kind) && kind != "interface"
            && refs.IsRule3Declaration(call.DeclarationId.OrDefault(), ReferenceMetadataIndex.BareOwnerFqn(owner));
    }

    // The nearest Kotlin accessor can have a different CLR name from the native
    // virtual it implements. The MethodImpl operand belongs to one override edge.
    static (TypeNode.Fqn Owner, string Accessor, TypeNode Return, MethodInfo Method)? ResolveNetClassSlot(
        SlotOverride[] overrides, CallableSlot callable, ReferenceMetadataIndex refs)
    {
        foreach (var marker in overrides)
        {
            var owner = marker.Owner;
            if (refs.ResolveNetType(owner) is not { IsClass: true } native) continue;
            if (!callable.Declaration || callable.Signature == null
                || !TryExactPropertySlot(callable.Signature, callable.MethodArity, refs, owner, marker.Member, marker.Kind, marker.DeclarationId, marker.NativeMethodKey,
                    out _, out var property, out var accessor, out var result, out var selected)
                || owner.Assembly == null && !HasOverridableAccessor(native, property, marker.Kind)) continue;
            return (owner, accessor, result, selected);
        }
        // A Kotlin alias class reaches its actual BCL base through the same
        // exact projected property identity, not an accessor-name convention.
        foreach (var marker in overrides)
        {
            var owner = marker.Owner;
            if (refs.IsAliasedOwner(owner) && refs.ResolveForeignProjectionType(owner) is { IsClass: true } native
                && callable.Declaration && callable.Signature != null
                && TryExactPropertySlot(callable.Signature, callable.MethodArity, refs, owner, marker.Member, marker.Kind, marker.DeclarationId, marker.NativeMethodKey,
                    out _, out var property, out var accessor, out var result, out var selected)
                // Exact alias selection has already checked the selected MethodDef.
                && (marker.DeclarationId != null || HasOverridableAccessor(native, property, marker.Kind)))
            {
                return (ReferenceMetadataIndex.ClrDefinitionType(native) with { Args = owner.Args }, accessor, result, selected);
            }
        }
        return null;
    }
}
