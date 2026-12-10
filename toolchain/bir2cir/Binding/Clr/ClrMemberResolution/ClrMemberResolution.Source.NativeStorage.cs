using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ClrMemberResolution
{
    internal static void StampSelectedField(BirGraphValue node, TypeNode owner, BirMemberReference reference)
    {
        var selectedOwner = BirGraphValue.CopyType(owner);
        switch (node)
        {
            case BirFieldGet field:
                field.OwnerType = selectedOwner; field.MemberRef = reference;
                field.ResolvedMemberReturn = BirGraphValue.CopyType(SignatureValueTypes.Of(reference.ReturnType.Value));
                break;
            case BirSetField field:
                field.OwnerType = selectedOwner; field.MemberRef = reference;
                field.ResolvedMemberReturn = BirGraphValue.CopyType(SignatureValueTypes.Of(reference.ReturnType.Value));
                break;
            case BirFieldSetExpression field:
                field.OwnerType = selectedOwner; field.MemberRef = reference;
                field.ResolvedMemberReturn = BirGraphValue.CopyType(SignatureValueTypes.Of(reference.ReturnType.Value));
                break;
            case BirStaticFieldGet field: field.OwnerType = selectedOwner; field.FieldRef = reference; break;
            case BirStaticFieldSet field: field.OwnerType = selectedOwner; field.FieldRef = reference; break;
            case BirLateinitGet field: field.OwnerType = selectedOwner; field.FieldRef = reference; break;
        }
    }

    // An override of a kotlin.Any member implements a System.Object virtual. That slot is an external base virtual
    // like any other, so it leaves bir2cir through the same MethodImpl channel: `requiresClrOverride` plus the exact
    // `clrOverrideRef`. Its provider is the configured core assembly's System.Object, and the slot is the one
    // overridable virtual declared there with the physical name this declaration was allocated and its parameter
    // count; anything other than exactly one fails. The selected MethodDef then travels as a native key, which
    // ResolveNativeOverrideSource links without another signature search. `objectOverride` is consumed here and
    // never reaches CIR, so no later layer can derive the slot from the method's spelling.
    static void ResolveObjectOverrideSource(ReferenceMetadataIndex bindingReferences, BirFunctionDeclaration method)
    {
        if (!method.ObjectOverride.IsPresent) return;
        var objectOverride = method.ObjectOverride.OrDefault();
        method.ObjectOverride = default;
        if (!objectOverride) return;
        if (method.Static.OrDefault())
            throw new InvalidOperationException($"bir2cir: static method '{method.Name.OrDefault()}' cannot override a System.Object slot");
        if (method.RequiresClrOverride.OrDefault() || method.PendingOverrideOwner.HasValue)
            throw new InvalidOperationException(
                $"bir2cir: '{method.Name.OrDefault()}' overrides a System.Object slot and another external base slot");
        var core = bindingReferences.CoreType("System.Object")
            ?? throw new InvalidOperationException("bir2cir: the core assembly declares no System.Object");
        var name = method.Name.OrDefault();
        var arity = method.Params.OrEmpty().Length;
        var slots = core.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(slot => slot.Name == name && slot.IsVirtual && !slot.IsFinal && !slot.IsGenericMethodDefinition
                && slot.GetParameters().Length == arity).ToList();
        if (slots.Count != 1)
            throw new InvalidOperationException(
                $"bir2cir: System.Object override '{name}' with {arity} parameter(s) selects {slots.Count} System.Object virtuals");
        method.PendingOverrideOwner = ReferenceMetadataIndex.ClrDefinitionType(core);
        method.PendingOverrideNativeKey = bindingReferences.NativeMethodKeyOf(slots[0]);
    }

    static void ResolveNativeOverrideSource(IReadOnlySet<string> bindingLocalTypes, ReferenceMetadataIndex bindingReferences, BirFunctionDeclaration method)
    {
        var owner = method.PendingOverrideOwner.OrDefault() as TypeNode.Fqn;
        if (owner == null) return;
        var open = ResolveOwnerType(owner, refs: bindingReferences) ?? throw new InvalidOperationException(
            $"bir2cir: override base owner '{owner.Name}' does not resolve to a .NET type");
        // The requirement bit and exact base slot are one binding result:
        // ilemit consumes this reference rather than reselecting an override.
        if (method.PendingOverrideNativeKey.OrDefault() is { } key)
            method.ClrOverrideRef = BirMemberReference.FromPhysical(ClrMemberReferences.MemberRefOf(bindingReferences, bindingLocalTypes,
                ClrDeclarationMatching.OverrideForNativeKey(bindingReferences, open, key, declaredOnly: true),
                MemberRefNode.Kinds.Method, open, owner.Args));
        else
        {
            var name = method.PendingOverrideMember.OrDefault() ?? method.Name.OrDefault();
            if (name == null || !method.Params.HasValue) return;
            var result = method.PendingOverrideReturn.OrDefault()
                ?? throw new InvalidOperationException($"bir2cir: override '{owner.Name}.{name}' is missing the exact base return descriptor");
            var arguments = method.Params.Value.Select((parameter, index) => parameter?.Type.OrDefault()
                ?? throw new InvalidOperationException($"bir2cir: override '{owner.Name}.{name}' param #{index} has an unreadable type node")).ToList();
            method.ClrOverrideRef = BirMemberReference.FromPhysical(SelectNativeOverrideBase(bindingLocalTypes,
                bindingReferences, owner, open, name, arguments, BirTypeLowering.CanonicalPhysicalSlotType(result)));
        }
        method.RequiresClrOverride = true;
        method.PendingOverrideOwner = default;
        method.PendingOverrideMember = default;
        method.PendingOverrideReturn = default;
        method.PendingOverrideNativeKey = default;
    }

    static MemberRefNode SelectedObjectField(IReadOnlySet<string> localTypes, ReferenceMetadataIndex refs,
        TypeNode.Fqn owner, bool metadataBuild)
    {
        var definition = refs.ResolveSelectedType(owner);
        var facts = ReferenceMetadataReader.TypeFacts(definition);
        var field = facts?.Companion != null
            ? ReferenceMetadataReader.SelectedCompanionSingleton(definition)
            : refs.ReadPublishedField(definition, facts?.SingletonFieldId
                ?? throw new InvalidOperationException($"The selected object '{owner.Name}' has no published singleton storage"),
                isStatic: true);
        if (field.DeclaringType != definition || field.IsLiteral)
            throw new InvalidOperationException($"The singleton storage selected by '{owner.Name}' is not a field on that declaration");
        return metadataBuild
            ? ClrMemberReferences.MetadataDeclaration(refs, field,
                new TypeNode.Fqn(definition.FullName, owner.Args is { Length: > 0 } arguments ? arguments : null))
            : ClrMemberReferences.FieldRefOf(refs, localTypes, field, definition, owner.Args ?? []);
    }

    static void ResolveNativeStorageSource(IReadOnlySet<string> bindingLocalTypes, ReferenceMetadataIndex bindingReferences,
        BirGraphValue node, Func<string, BirStaticFieldGet> stdlibSingleton, bool metadataBuild = false)
    {
        if (node is BirStaticFieldGet pending && pending.PendingStdlibSingleton.OrDefault() is { } classifier)
        {
            var singleton = (stdlibSingleton ?? throw new InvalidOperationException("No stdlib singleton binding in this lowering context"))(classifier);
            pending.OwnerType = singleton.OwnerType;
            pending.Name = singleton.Name;
            pending.FieldRef = singleton.FieldRef;
            pending.LocalFieldDefinition = singleton.LocalFieldDefinition;
            pending.PendingStdlibSingleton = default;
            return;
        }
        if (node is BirStaticFieldGet objectRead && objectRead.ObjectValue.OrDefault())
        {
            objectRead.ObjectValue = default;
            if (objectRead.LocalFieldDefinition == null)
            {
                var owner = objectRead.OwnerType.OrDefault() as TypeNode.Fqn
                    ?? throw new InvalidOperationException("Singleton load has no selected object classifier");
                var reference = BirMemberReference.FromPhysical(
                    SelectedObjectField(bindingLocalTypes, bindingReferences, owner, metadataBuild));
                StampSelectedField(objectRead, ExactDeclaringOwner(reference), reference);
                objectRead.Name = reference.Name;
                LocalFieldDefinitions.ConsumePublishedFieldId(objectRead);
            }
            return;
        }
        // Local storage has already been selected by its producer. Neither a
        // rewritten owner application nor a reference twin may replace it.
        if (node.LocalFieldDefinition != null) return;
        // A bound operation already carries its kind, owner application and
        // dispatch. Only unresolved operations enter the storage selectors.
        (BirMemberReference selected, IBirExpression value) = node switch
        {
            BirPropertyGet read => (read.MemberRef.OrDefault(), null),
            BirPropertySet write => (write.MemberRef.OrDefault(), write.Value.OrDefault()),
            BirFieldGet read => (read.MemberRef.OrDefault(), null),
            BirFieldSetExpression write => (write.MemberRef.OrDefault(), write.Value.OrDefault()),
            BirSetField write => (write.MemberRef.OrDefault(), write.Value.OrDefault()),
            BirStaticFieldSet write => (write.FieldRef.OrDefault(), write.Value.OrDefault()),
            _ => default,
        };
        if (selected != null)
        {
            if (value != null)
                MarkNativeWrittenSlot(bindingLocalTypes, bindingReferences, value,
                    NativeStorageWrittenSlot(selected.Kind.Value, selected.ReturnType.Value,
                        selected.ParameterTypes.OrEmpty(), selected.DeclaringType.Value));
            return;
        }

        switch (node)
        {
            case BirPropertyGet read:
                WriteNativeStorage(read, SelectNativePropertyStorage(bindingLocalTypes, bindingReferences, read.Type.OrDefault(), read.Name.OrDefault(),
                    false, read.Static.OrDefault(), read.Super.OrDefault()));
                break;
            case BirPropertySet write:
                var property = SelectNativePropertyStorage(bindingLocalTypes, bindingReferences, write.Type.OrDefault(), write.Name.OrDefault(),
                    true, write.Static.OrDefault(), write.Super.OrDefault());
                WriteNativeStorage(write, property);
                MarkNativeWrittenSlot(bindingLocalTypes, bindingReferences, write.Value.OrDefault(), property.WrittenSlot);
                break;
            case BirEventAdd add:
                ResolveNativeEventSource(bindingLocalTypes, bindingReferences, add);
                break;
            case BirEventRemove remove:
                ResolveNativeEventSource(bindingLocalTypes, bindingReferences, remove);
                break;
        }
    }

    static void MarkNativeWrittenSlot(IReadOnlySet<string> bindingLocalTypes, ReferenceMetadataIndex bindingReferences, IBirExpression value, TypeNode slot)
    {
        if (value is BirGraphValue expression) MarkDelegateSlot(expression, slot, bindingReferences, bindingLocalTypes);
    }

    static BirCast NativeEventHandler(OptionalField<IBirExpression> handler, TypeNode target)
        // The selected accessor owns the stack view, not the delegate value's
        // identity. MOVE the actual operand under the new checked view.
        => new() { Type = target, E = handler.IsPresent ? handler : OptionalField<IBirExpression>.Null };

    static void ResolveNativeEventSource(IReadOnlySet<string> bindingLocalTypes, ReferenceMetadataIndex bindingReferences, BirEventAdd node)
    {
        var selected = SelectNativeEventStorage(bindingLocalTypes, bindingReferences, node.Type.OrDefault(), node.Event.OrDefault(),
            node.Static.OrDefault(), node.NativeDeclaringOwner.OrDefault(), node.NativeMethodKey.OrDefault(), node.EventDeclarationId.OrDefault(), "add");
        node.NativeDeclaringOwner = default; node.NativeMethodKey = default; node.EventDeclarationId = default;
        node.Type = selected.Owner; node.Accessor = selected.Accessor;
        node.MemberRef = BirMemberReference.FromPhysical(selected.Reference);
        node.Handler = NativeEventHandler(node.Handler, selected.WrittenSlot);
        node.ResolvedMemberReturn = selected.DeclaredReturn;
        if (selected.Dispatch != null) node.Dispatch = selected.Dispatch;
    }

    static void ResolveNativeEventSource(IReadOnlySet<string> bindingLocalTypes, ReferenceMetadataIndex bindingReferences, BirEventRemove node)
    {
        var selected = SelectNativeEventStorage(bindingLocalTypes, bindingReferences, node.Type.OrDefault(), node.Event.OrDefault(),
            node.Static.OrDefault(), node.NativeDeclaringOwner.OrDefault(), node.NativeMethodKey.OrDefault(), node.EventDeclarationId.OrDefault(), "remove");
        node.NativeDeclaringOwner = default; node.NativeMethodKey = default; node.EventDeclarationId = default;
        node.Type = selected.Owner; node.Accessor = selected.Accessor;
        node.MemberRef = BirMemberReference.FromPhysical(selected.Reference);
        node.Handler = NativeEventHandler(node.Handler, selected.WrittenSlot);
        node.ResolvedMemberReturn = selected.DeclaredReturn;
        if (selected.Dispatch != null) node.Dispatch = selected.Dispatch;
    }

    static void WriteNativeStorage(BirPropertyGet node, NativeStorageSelection selected)
    {
        node.Type = selected.Owner; node.Member = selected.Member;
        if (selected.Accessor != null) node.Accessor = selected.Accessor;
        node.MemberRef = BirMemberReference.FromPhysical(selected.Reference); node.DeclarationId = default;
        node.ResolvedMemberReturn = selected.DeclaredReturn;
        if (selected.Dispatch != null) node.Dispatch = selected.Dispatch;
    }

    static void WriteNativeStorage(BirPropertySet node, NativeStorageSelection selected)
    {
        node.Type = selected.Owner; node.Member = selected.Member;
        if (selected.Accessor != null) node.Accessor = selected.Accessor;
        node.MemberRef = BirMemberReference.FromPhysical(selected.Reference); node.DeclarationId = default;
        node.ResolvedMemberReturn = selected.DeclaredReturn;
        if (selected.Dispatch != null) node.Dispatch = selected.Dispatch;
    }

}
