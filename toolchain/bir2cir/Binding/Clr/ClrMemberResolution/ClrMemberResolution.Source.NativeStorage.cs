using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using DotKt.Toolchain;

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
    // `clrOverrideRef`. The role is the selected kotlin.Any member: the target of the declaration's override edge to
    // kotlin.Any, or, for a declaration of kotlin.Any itself, that declaration. It never comes from the name an
    // overriding declaration was allocated: an Object override that ties with another member may be placed under a
    // different physical name. kotlin.Any declares exactly three members, so the member decodes to one System.Object
    // virtual whose whole descriptor is fixed by the role -- name, `Object` parameters of the edge's arity, and
    // return type. That descriptor must match exactly one overridable MethodDef on the configured core
    // assembly's System.Object, which then travels as a native key that ResolveNativeOverrideSource links without
    // another search. `objectOverride` is consumed here and never reaches CIR.
    sealed record ObjectSlotRole(string Slot, int Arity, string Return);

    static readonly Dictionary<string, ObjectSlotRole> ObjectSlotRoles = new(StringComparer.Ordinal)
    {
        ["toString"] = new("ToString", 0, "System.String"),
        ["hashCode"] = new("GetHashCode", 0, "System.Int32"),
        ["equals"] = new("Equals", 1, "System.Boolean"),
    };

    // Override edges are consumed at representation entry (BirTypeLowering), before this binding runs. The role of
    // an Object override is captured there, as the Kotlin facts of its edges to kotlin.Any.
    internal static void CaptureObjectSlotRole(BirFunctionDeclaration method,
        Func<string, SourceModuleIndex.Declaration?> selectStdlibDeclaration)
    {
        if (!method.ObjectOverride.OrDefault()) return;
        var edges = method.Overrides.OrEmpty();
        // The builtin's own declarations have no override edge. Only the
        // selected stdlib declaration, not the enclosing name, proves this case.
        if (edges.Length == 0
            && method.DeclarationId.OrDefault() is { } id
            && selectStdlibDeclaration?.Invoke(id) is { Owner: "kotlin.Any", Static: false } declaration)
        {
            var role = ObjectSlotRoles.FirstOrDefault(pair => pair.Key == declaration.Name
                || pair.Value.Slot == declaration.Name);
            method.ObjectSlotRoleEdges = [(role.Key, "method", method.Params.OrEmpty().Length, declaration)];
            return;
        }
        method.ObjectSlotRoleEdges = edges
            .Where(edge => edge.Owner.OrDefault() is TypeNode.Fqn {
                Name: "kotlin.Any", Assembly: null, ProducerRelative: not true, Args: null or { Length: 0 },
            } owner && (owner.KotlinAssembly == null
                || ManagedReferenceCatalog.PhysicalAssemblyName(owner.KotlinAssembly)
                    == ManagedReferenceCatalog.StdlibAssemblyName(metadataBuild: false)))
            .Select(edge => (edge.Member.OrDefault(), edge.Kind.OrDefault(), edge.Arity.OrDefault(),
                selectStdlibDeclaration?.Invoke(edge.DeclarationId.OrDefault()))).ToArray();
    }

    static ObjectSlotRole DecodeObjectSlotRole(string member) =>
        member != null && ObjectSlotRoles.TryGetValue(member, out var kotlin) ? kotlin
            : ObjectSlotRoles.Values.FirstOrDefault(known => known.Slot == member);

    // An override edge is Kotlin vocabulary, even when the declaration has been renamed for CLR placement.
    static ObjectSlotRole ObjectSlotRoleOf((string Member, string Kind, int Arity) edge, string context)
    {
        var member = edge.Member;
        if (member == null || !ObjectSlotRoles.TryGetValue(member, out var role))
            throw new InvalidOperationException(
                $"bir2cir: {context} overrides kotlin.Any member '{member ?? "<missing>"}', which kotlin.Any does not declare");
        if (edge.Kind != "method" || edge.Arity != role.Arity)
            throw new InvalidOperationException(
                $"bir2cir: {context} overrides kotlin.Any.{member} as {edge.Kind ?? "<missing>"} with arity "
                + $"{edge.Arity}, but that member is a method of arity {role.Arity}");
        return role;
    }

    static void ResolveObjectOverrideSource(ReferenceMetadataIndex bindingReferences, BirFunctionDeclaration method,
        string enclosingClass)
    {
        if (!method.ObjectOverride.IsPresent) return;
        var objectOverride = method.ObjectOverride.OrDefault();
        method.ObjectOverride = default;
        if (!objectOverride) return;
        var context = $"'{method.Name.OrDefault()}' in {enclosingClass ?? "<no class>"}";
        if (method.Static.OrDefault())
            throw new InvalidOperationException($"bir2cir: static method {context} cannot override a System.Object slot");
        if (method.RequiresClrOverride.OrDefault() || method.PendingOverrideOwner.HasValue)
            throw new InvalidOperationException(
                $"bir2cir: {context} overrides a System.Object slot and another external base slot");
        var edges = method.ObjectSlotRoleEdges ?? [];
        method.ObjectSlotRoleEdges = null;
        if (edges.Count != 1)
            throw new InvalidOperationException(
                $"bir2cir: Object override {context} carries {edges.Count} override edge(s) to kotlin.Any; its role needs one selected declaration");
        var edge = edges[0];
        var claimed = ObjectSlotRoleOf((edge.Member, edge.Kind, edge.Arity), context);
        if (edge.Selected is not { Owner: "kotlin.Any", Static: false } selected
            || selected.ParameterCount != edge.Arity || DecodeObjectSlotRole(selected.Name) != claimed)
            throw new InvalidOperationException($"bir2cir: Object override {context} does not match its selected kotlin.Any declaration");
        // The metadata twin keeps kotlin.Any's nominal signature (including
        // kotlin.String, Int and Boolean). Only its runtime projection implements
        // the System.Object slot. Keep the Kotlin override and its spelling in both.
        if (!bindingReferences.EmitsReferenceStdlib)
            BindCoreObjectOverride(bindingReferences, method, claimed, context);
    }

    // A compiler-authored CLR method selects its fixed slot at creation. It
    // does not fabricate a Kotlin declaration edge to get that slot later.
    internal static BirFunctionDeclaration AuthoredClrObjectOverride(ReferenceMetadataIndex refs,
        BirFunctionDeclaration method, string slot)
    {
        var context = $"authored CLR override '{method.Name.OrDefault()}'";
        var role = ObjectSlotRoles.Values.Single(role => role.Slot == slot);
        if (method.Params.OrEmpty().Length != role.Arity)
            throw new InvalidOperationException($"bir2cir: {context} does not match System.Object.{slot} arity");
        BindCoreObjectOverride(refs, method, role, context);
        return method;
    }

    static void BindCoreObjectOverride(ReferenceMetadataIndex bindingReferences, BirFunctionDeclaration method,
        ObjectSlotRole role, string context)
    {
        var core = bindingReferences.CoreType("System.Object")
            ?? throw new InvalidOperationException("bir2cir: the core assembly declares no System.Object");
        var slots = core.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(slot => slot.Name == role.Slot && slot.IsVirtual && !slot.IsFinal && !slot.IsGenericMethodDefinition
                && slot.ReturnType.FullName == role.Return
                && slot.GetParameters().Select(parameter => parameter.ParameterType.FullName)
                    .SequenceEqual(Enumerable.Repeat(core.FullName, role.Arity)))
            .ToList();
        if (slots.Count != 1)
            throw new InvalidOperationException(
                $"bir2cir: Object override {context} has role System.Object.{role.Slot}, whose exact descriptor matches "
                + $"{slots.Count} overridable System.Object declaration(s)");
        method.PendingOverrideOwner = ReferenceMetadataIndex.ClrDefinitionType(core);
        method.PendingOverrideNativeKey = bindingReferences.NativeMethodKeyOf(slots[0]);
    }

    static void ResolveNativeOverrideSource(IReadOnlySet<string> bindingLocalTypes, ReferenceMetadataIndex bindingReferences,
        BirFunctionDeclaration method, BirClassDefinition enclosingClass, SupertypeGraph.PhysicalBaseApplications physicalBases)
    {
        var owner = method.PendingOverrideOwner.OrDefault() as TypeNode.Fqn;
        if (owner == null) return;
        var open = ResolveOwnerType(owner, refs: bindingReferences) ?? throw new InvalidOperationException(
            $"bir2cir: override base owner '{owner.Name}' does not resolve to a .NET type");
        // The requirement bit and exact base slot are one binding result:
        // ilemit consumes this reference rather than reselecting an override.
        var key = method.PendingOverrideNativeKey.OrDefault() ?? throw new InvalidOperationException(
            $"bir2cir: override '{owner.Name}.{method.Name.OrDefault()}' carries "
            + "no selected base method; its producer must record the base slot it selected");
        var selected = ClrDeclarationMatching.OverrideForNativeKey(bindingReferences, open, key, declaredOnly: true);
        var reference = open is { IsClass: true, IsGenericTypeDefinition: true }
            ? ClrMemberReferences.MethodOnPhysicalOwner(bindingReferences, bindingLocalTypes, selected, open,
                (physicalBases ?? throw new InvalidOperationException("Generic base override has no physical hierarchy"))
                    .Require(enclosingClass, selected.DeclaringType).Args)
            : ClrMemberReferences.MemberRefOf(bindingReferences, bindingLocalTypes, selected,
                MemberRefNode.Kinds.Method, open, owner.Args);
        method.ClrOverrideRef = BirMemberReference.FromPhysical(reference);
        method.RequiresClrOverride = true;
        ClearPendingNativeOverride(method);
    }

    // A published class bridge discharges the same pending obligation only
    // when its attached descriptor holds the exact selected MethodDef.
    internal static void DischargePendingNativeOverride(BirFunctionDeclaration method, BirMethodImpl attached,
        ReferenceMetadataIndex references)
    {
        if (method?.PendingOverrideOwner.OrDefault() is TypeNode.Fqn
            && method.PendingOverrideNativeKey.OrDefault() is { } key
            && attached.SelectedReferenceMethod is { DeclaringType.IsInterface: false } selected
            && references.MatchesNativeMethod(selected, key))
            ClearPendingNativeOverride(method);
    }

    static void ClearPendingNativeOverride(BirFunctionDeclaration method)
    {
        method.PendingOverrideOwner = default;
        method.PendingOverrideNativeKey = default;
    }

    static MemberRefNode SelectedObjectField(IReadOnlySet<string> localTypes, ReferenceMetadataIndex refs,
        TypeNode.Fqn owner, bool metadataBuild)
    {
        var definition = refs.ResolveSelectedType(owner);
        var facts = ReferenceMetadataReader.TypeFacts(definition);
        var field = facts?.Companion != null
            ? ReferenceMetadataReader.SelectedCompanionSingleton(definition)
            : (FieldInfo)refs.ReadSelectedMember(definition.Module, MemberTypes.Field, facts?.SingletonField
                ?? throw new InvalidOperationException($"The selected object '{owner.Name}' has no published singleton storage"));
        if (field.DeclaringType != definition || !field.IsStatic || field.IsLiteral)
            throw new InvalidOperationException($"The singleton storage selected by '{owner.Name}' is not a field on that declaration");
        return metadataBuild
            ? ClrMemberReferences.MetadataDeclaration(refs, field,
                new TypeNode.Fqn(definition.FullName, owner.Args is { Length: > 0 } arguments ? arguments : null))
            : ClrMemberReferences.FieldRefOf(refs, localTypes, field, definition, owner.Args ?? []);
    }

    internal static void BindReferencedObjectField(BirStaticFieldGet read, ReferenceMetadataIndex refs,
        IReadOnlySet<string> localTypes = null, bool metadataBuild = false)
    {
        var owner = read.OwnerType.OrDefault() as TypeNode.Fqn
            ?? throw new InvalidOperationException("Singleton load has no selected object classifier");
        var reference = BirMemberReference.FromPhysical(SelectedObjectField(localTypes, refs, owner, metadataBuild));
        StampSelectedField(read, ExactDeclaringOwner(reference), reference);
        read.Name = reference.Name;
        read.ObjectValue = default;
        LocalFieldDefinitions.ConsumePublishedFieldId(read);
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
            if (objectRead.LocalFieldDefinition == null)
                BindReferencedObjectField(objectRead, bindingReferences, bindingLocalTypes, metadataBuild);
            else objectRead.ObjectValue = default;
            return;
        }
        // Local storage has already been selected by its producer. Neither a
        // rewritten owner application nor a reference twin may replace it.
        if (node.LocalFieldDefinition != null) return;
        // A projected property that survived receiver adaptation is now a
        // direct operation. Promote its selected storage, without searching.
        switch (node)
        {
            case BirPropertyGet { SelectedStorage.HasValue: true } read:
                read.MemberRef = SelectedPropertyStorage(read.MemberRef, read.SelectedStorage);
                read.SelectedStorage = default;
                break;
            case BirPropertySet { SelectedStorage.HasValue: true } write:
                write.MemberRef = SelectedPropertyStorage(write.MemberRef, write.SelectedStorage);
                write.SelectedStorage = default;
                break;
        }
        // A bound operation already carries its kind, owner application and dispatch.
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
                    SelectedStorageValueType(selected, write: true));
            return;
        }

        switch (node)
        {
            case BirPropertyGet or BirPropertySet:
                throw new InvalidOperationException("bir2cir: native property operand lacks a selected storage reference");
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
