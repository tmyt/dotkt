using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class DeclarationIdentityBinding
{
    internal static void ValidateImportedCallSelections(BirGraphValue root, string path)
    {
        Action<BirGraphValue> visit = null;
        visit = Visit;
        Visit(root);
        void Visit(BirGraphValue node)
        {
            // Inspect input before lowering can create physical calls that do not
            // correspond to a Kotlin frontend selection. Neither spelling nor the
            // projected receiver type can stand in for that selection.
            switch (node)
            {
                case BirCallStatic call when !call.ClrAwaitBridge.OrDefault() && !call.AnySlot.OrDefault() && !call.ClrFlagsOperation.HasValue
                    && !call.DeclarationId.HasValue && !call.NativeMethodKey.HasValue && !call.MemberRef.HasValue
                    && !call.LocalMethodDefinitionSlot.HasValue:
                    if ((call.Owner.OrDefault() ?? call.CalleeOwner.OrDefault() ?? call.OwnerType.OrDefault())
                        is TypeNode.Fqn { DeclarationAssembly: not null } staticOwner)
                        MissingSelection(staticOwner, call.Method.OrDefault());
                    break;
                case BirCallInstance call when call.OwnerType.OrDefault() is TypeNode.Fqn { DeclarationAssembly: not null } owner
                    && !call.ClrAwaitBridge.OrDefault() && !call.AnySlot.OrDefault() && !call.ClrFlagsOperation.HasValue
                    && !call.ExternalMember.HasValue
                    && !call.DeclarationId.HasValue && !call.NativeMethodKey.HasValue && !call.MemberRef.HasValue
                    && !call.Overrides.OrEmpty().Any(edge => edge.DeclarationId.HasValue || edge.NativeMethodKey.HasValue):
                    MissingSelection(owner, call.Method.OrDefault());
                    break;
                case BirNativeStatic call when !call.NativeMethodKey.HasValue && !call.MemberRef.HasValue:
                    RequireSelectedNativeOwner(call.Type.OrDefault(), call.Method.OrDefault()); break;
                case BirNativeInstance call when !call.NativeMethodKey.HasValue && !call.MemberRef.HasValue:
                    RequireSelectedNativeOwner(call.Type.OrDefault(), call.Method.OrDefault()); break;
                case BirGenericStatic call when !call.NativeMethodKey.HasValue && !call.MemberRef.HasValue:
                    RequireSelectedNativeOwner(call.Type.OrDefault(), call.Method.OrDefault()); break;
                case BirGenericInstance call when !call.NativeMethodKey.HasValue && !call.MemberRef.HasValue:
                    RequireSelectedNativeOwner(call.Type.OrDefault(), call.Method.OrDefault()); break;
                case BirConstrainedCall call when !call.NativeMethodKey.HasValue && !call.MemberRef.HasValue
                    && !call.DeclarationId.HasValue && !call.LocalMethodDefinitionSlot.HasValue:
                    RequireSelectedNativeOwner(call.Iface.OrDefault(), call.Method.OrDefault()); break;
                case BirFieldGet field:
                    RequireFieldSelection(field.OwnerType.OrDefault(), field.Name.OrDefault(), field.SourceFieldId,
                        field.NativeFieldKey, field.MemberRef.HasValue); break;
                case BirFieldSetExpression field:
                    RequireFieldSelection(field.OwnerType.OrDefault(), field.Name.OrDefault(), field.SourceFieldId,
                        field.NativeFieldKey, field.MemberRef.HasValue); break;
                case BirSetField field:
                    RequireFieldSelection(field.OwnerType.OrDefault(), field.Name.OrDefault(), field.SourceFieldId,
                        field.NativeFieldKey, field.MemberRef.HasValue); break;
                case BirStaticFieldGet field when !field.ObjectValue.OrDefault():
                    RequireFieldSelection(field.OwnerType.OrDefault(), field.Name.OrDefault(), field.SourceFieldId,
                        field.NativeFieldKey, field.FieldRef.HasValue); break;
                case BirStaticFieldSet field:
                    RequireFieldSelection(field.OwnerType.OrDefault(), field.Name.OrDefault(), field.SourceFieldId,
                        field.NativeFieldKey, field.FieldRef.HasValue); break;
                case BirLateinitGet field:
                    RequireFieldSelection(field.OwnerType.OrDefault(), field.Name.OrDefault(), field.SourceFieldId,
                        default, field.FieldRef.HasValue); break;
                case BirEventGet read:
                    RequireEventSelection(read.Type.OrDefault(), read.Name.OrDefault(), read.EventDeclarationId, read.NativeEvent.HasValue);
                    break;
                case BirClrEventForwarder forwarder:
                    RequireEventSelection(forwarder.OwnerType.OrDefault(), forwarder.Name.OrDefault(),
                        forwarder.TargetEventDeclarationId, forwarder.NativeEvent.HasValue);
                    break;
            }
            node.VisitChildren(visit);

            void RequireSelectedNativeOwner(TypeNode type, string method)
            {
                if (type is TypeNode.Fqn { DeclarationAssembly: not null } owner)
                    MissingSelection(owner, method);
            }

            void RequireEventSelection(TypeNode type, string name, OptionalField<string> local, bool native)
            {
                if (type is not TypeNode.Fqn owner || local.HasValue == native
                    || local.HasValue && (owner.DeclarationAssembly != null || string.IsNullOrEmpty(local.Value)))
                    throw new InvalidOperationException($"bir2cir: {path}: event '{(type as TypeNode.Fqn)?.Name}.{name}' must have exactly one selected declaration");
            }

            void RequireFieldSelection(TypeNode type, string name, OptionalField<string> id, OptionalField<string> key, bool reference)
            {
                if (type is not TypeNode.Fqn { DeclarationAssembly: not null } owner || reference
                    || key.HasValue || owner.KotlinAssembly != null && id.HasValue) return;
                throw new InvalidOperationException($"bir2cir: {path}: imported field '{owner.Name}.{name}' has no selected declaration");
            }

            void MissingSelection(TypeNode.Fqn owner, string method) => throw new InvalidOperationException(
                $"bir2cir: {path}: imported call '{owner.Name}.{method}' has no selected declaration");
        }
    }

    enum ReferencedAction { Skip, MarkIntrinsic, MarkFactory, Bind }
    readonly record struct ReferencedPlan(ReferencedAction Action, string Name = null);

    // Owning calls consume the selected declaration without a signature or
    // overload search at this boundary.
    static ReferencedPlan PlanReferencedBinding(string kind, string id, ReferenceMetadataIndex refs,
        IReadOnlySet<string> localIds, bool coroutineContext, bool factoryMarker, bool deferUnknown)
    {
        if (localIds.Contains(id) || coroutineContext) return new(ReferencedAction.Skip);
        if (!refs.TryDeclarationIdentity(id, out var name, out var owner, out var intrinsic, out _))
        {
            if (deferUnknown) return new(ReferencedAction.Skip);
            throw new InvalidOperationException($"bir2cir: referenced frontend declaration identity '{id}' has no trusted physical binding");
        }
        if (intrinsic != null)
        {
            // kotc lifts static intrinsic references through an ordinary call,
            // which is also where any ABI adaptation belongs.
            if (kind == "newDelegate")
                throw new InvalidOperationException($"bir2cir: selected intrinsic declaration '{id}' requires a callable adapter");
            return new(ReferencedAction.MarkIntrinsic, name);
        }
        if (refs.TryDeclarationArrayFactory(id, out _, out _) && kind == "callStatic" && (!factoryMarker || deferUnknown))
            return new(ReferencedAction.MarkFactory);
        if (deferUnknown && kind is "callInstance" or "constrainedCall"
            && (refs.TryResolveClrOwner(refs.DeclarationOwner(id), out _, out _) || AliasHelperHoist.IsNativeArrayOwner(owner))) return new(ReferencedAction.Skip);
        return new(ReferencedAction.Bind, name);
    }

    internal static BirFileDeclaration BindReferenced(BirFileDeclaration root, ReferenceMetadataIndex refs,
        IReadOnlySet<string> localIds, bool deferUnknown = false, bool preserveForScalarResolution = false)
    {
        BirGraphValue Walk(BirGraphValue node)
        {
            if (node is IBirExecutablePayload) return node;
            node.VisitChildSlots(slot => slot.Replace(Walk(slot.Value)));
            if (node is not (BirCallStatic or BirCallInstance or BirConstrainedCall or BirNewDelegate or BirNewBoundDelegate)
                || !node.DeclarationIdentityFact.HasValue) return node;
            var id = node.DeclarationIdentityFact.Value;
            // A compiler-owned physical ID already has a scoped owner. Leave
            // the selected MethodDef to the exact CLR operand binder instead
            // of looking it up in the Kotlin declaration surface.
            var owner = node switch {
                BirCallInstance call => call.OwnerType.OrDefault(),
                BirCallStatic call => call.Owner.OrDefault() ?? call.CalleeOwner.OrDefault() ?? call.OwnerType.OrDefault(),
                BirConstrainedCall call => call.Iface.OrDefault(),
                BirNewDelegate call => call.CalleeOwner.OrDefault(),
                BirNewBoundDelegate call => call.CalleeOwner.OrDefault() ?? call.OwnerType.OrDefault(),
                _ => null,
            };
            if (owner is TypeNode.Fqn scoped && refs.HasPublishedMethodDefinition(scoped, id)) return node;
            var kind = ((BirGraphNode)node).Tag;
            var context = node is BirCallStatic read && SuspendColdLowering.IsCoroutineContextRead(read, refs.SelectedStdlibDeclaration);
            var plan = PlanReferencedBinding(kind, id, refs, localIds, context,
                node is BirCallStatic factory && factory.DeclarationReferencedFactory.HasValue, deferUnknown);
            switch (plan.Action)
            {
                case ReferencedAction.Skip: return node;
                case ReferencedAction.MarkIntrinsic:
                    switch (node) {
                        case BirCallStatic call: call.DeclarationReferencedIntrinsic = true; break;
                        case BirCallInstance call: call.DeclarationReferencedIntrinsic = true; break;
                        case BirConstrainedCall call: call.DeclarationReferencedIntrinsic = true; break;
                        case BirNewBoundDelegate call: call.DeclarationReferencedIntrinsic = true; break;
                    }
                    return node;
                case ReferencedAction.MarkFactory:
                    ((BirCallStatic)node).DeclarationReferencedFactory = true;
                    return node;
            }
            var consumeIdentity = !deferUnknown && !preserveForScalarResolution;
            if (node is (BirCallStatic or BirCallInstance or BirConstrainedCall or BirNewDelegate or BirNewBoundDelegate) && node.ApplicationTypeArguments.OrEmpty().Length != 0)
                node.SelectedGenericCallable = id;
            switch (node)
            {
                case BirCallStatic call:
                    var selectedOwner = refs.SelectedReferenceMemberOwner(id);
                    call.Method = plan.Name; call.Owner = selectedOwner; call.CalleeOwner = selectedOwner;
                    call.Prop = default; call.DeclarationReferencedFactory = default;
                    if (consumeIdentity) call.DeclarationId = default;
                    break;
                case BirCallInstance call:
                    call.Method = plan.Name; call.Prop = default;
                    if (consumeIdentity) call.DeclarationId = default;
                    break;
                case BirConstrainedCall call:
                    call.Method = plan.Name; call.Prop = default;
                    if (consumeIdentity) call.DeclarationId = default;
                    break;
                case BirNewDelegate call:
                    call.Method = plan.Name; call.CalleeOwner = refs.SelectedReferenceMemberOwner(id);
                    if (consumeIdentity) call.DeclarationId = default;
                    break;
                case BirNewBoundDelegate call:
                    call.Method = plan.Name;
                    if (consumeIdentity) call.DeclarationId = default;
                    break;
            }
            return node;
        }
        Walk(root);
        return root;
    }

}
