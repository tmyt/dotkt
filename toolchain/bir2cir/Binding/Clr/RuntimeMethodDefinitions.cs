using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Identity of a selected declaration in the lowering graph, not a source ID
// or an eventual metadata table row number.
internal sealed class MethodDefinitionIdentity
{
    internal FieldDefinitionIdentity ProjectedField { get; set; }
    internal string CompilerOverrideKey { get; set; }
    internal ProjectedOverrideOrigin OverrideOrigin { get; set; }
    internal (MethodRole Role, string Source)? GeneratedFrom { get; set; }
    internal string EventDeclaration { get; set; }
    internal List<(BirMethodImpl Slot, bool IsInterface)> ImplicitDispatchSlots { get; set; }
    internal List<(string Target, TypeNode Owner, MethodInfo Reference)> ShadowedClassSlots { get; set; }
    internal bool NativeResultEntry { get; set; }
    internal IReadOnlyList<string> HostedClosureCaptures { get; set; }
}
internal sealed record ProjectedOverrideOrigin(string Owner, string DeclarationId, BirOverride[] Lineage);
internal sealed record LocalEventAccessors(MethodDefinitionIdentity Add, MethodDefinitionIdentity Remove, MethodDefinitionIdentity Raise);
internal sealed record LocalPropertyAccessors(MethodDefinitionIdentity Get, MethodDefinitionIdentity Set);

static partial class RuntimeMethodDefinitions
{
    internal static TypeNode.Fqn ExternalOwner(BirMemberReference reference)
    {
        var owner = (TypeNode.Fqn)reference.DeclaringType.Value;
        return new TypeNode.Fqn(owner.Name, owner.Args) { Assembly = reference.Assembly.Value };
    }

    internal static BirMethodDefinition SelectExternal(MethodInfo method, ReferenceMetadataIndex refs)
    {
        if (method.IsConstructedGenericMethod) method = method.GetGenericMethodDefinition();
        method = ClrMemberReferences.OpenDeclarationOf(method);
        var declaring = method.DeclaringType;
        if (declaring.IsConstructedGenericType)
            throw new InvalidOperationException("bir2cir: selected method does not have an open declaring definition");
        var frame = declaring.GetGenericArguments().Select(parameter => (TypeNode)new TypeNode.Tv(
            "type", parameter.GenericParameterPosition)).ToArray();
        return new BirMethodDefinition {
            MemberRef = ClrMemberReferences.MemberRefOf(refs, null, method, MemberRefNode.Kinds.Method,
                declaring, frame),
            FromHandleRef = ClrMemberReferences.FromMethodHandle(refs),
            Ret = ClrMemberReferences.MethodHandleResult(refs),
        };
    }

    internal static BirMethodDefinition SelectExternal(MemberRefNode reference, ReferenceMetadataIndex refs)
        => new() {
            MemberRef = OpenDefinition(reference),
            FromHandleRef = ClrMemberReferences.FromMethodHandle(refs),
            Ret = ClrMemberReferences.MethodHandleResult(refs),
        };

    internal static BirConstructedMethodInfo SelectConstructedExternal(MemberRefNode reference,
        TypeNode[] typeArguments, MethodInfo declaration, ReferenceMetadataIndex refs) => new() {
            MemberRef = reference,
            TypeArgs = typeArguments,
            FromHandleRef = ClrMemberReferences.FromMethodHandle(refs),
            Ret = ClrMemberReferences.MethodHandleResult(refs),
            _resolvedMethodTypeParams = ClrMemberResolution.NativeResolvedMethodTypeParameters(declaration, typeArguments.Length, refs),
        };

    internal static BirFieldInfo SelectExternalField(MemberRefNode reference, bool applied, ReferenceMetadataIndex refs)
        => new() {
            MemberRef = applied ? reference : OpenDefinition(reference),
            FieldType = applied ? SupertypeGraph.SubstOwnerTvs(SignatureValueTypes.Of(reference.ReturnType),
                ((TypeNode.Fqn)reference.DeclaringType).Args ?? []) : default(OptionalField<TypeNode>),
            FromHandleRef = ClrMemberReferences.FromFieldHandle(refs),
        };

    static MemberRefNode OpenDefinition(MemberRefNode reference)
    {
        var declaring = (TypeNode.Fqn)reference.DeclaringType;
        var frame = declaring.Args?.Select((_, index) => (TypeNode)new TypeNode.Tv("type", index)).ToArray();
        return reference with { DeclaringType = declaring with { Args = frame } };
    }

    internal static MethodDefinitionIdentity IdentityOf(BirFunctionDeclaration method) =>
        method.LocalMethodDefinition ??= new MethodDefinitionIdentity();

    // A new declaration owns a fresh MethodDef. Copied operands still refer
    // to their selected targets unless the producing transformation retargets them.
    internal static T CloneForNewDefinitions<T>(T source) where T : BirGraphValue =>
        CloneForNewDefinitions(source, out _);

    internal static T CloneForNewDefinitions<T>(T source, out IReadOnlyDictionary<MethodDefinitionIdentity, BirFunctionDeclaration> copies)
        where T : BirGraphValue
    {
        var result = ExecutableLocalBindings.Instantiate(source);
        var owned = new Dictionary<MethodDefinitionIdentity, BirFunctionDeclaration>();
        var events = new List<BirClrEventBacking>();
        var properties = new List<BirPropertyDeclaration>();
        var closures = new List<BirClassDefinition>();
        result.Visit(node => {
            if (node is BirClrEventBacking { SelectedEventAccessors: not null } declaration) events.Add(declaration);
            if (node is BirPropertyDeclaration { SelectedPropertyAccessors: not null } property) properties.Add(property);
            if (node is BirClassDefinition { ClosureInvokeDefinition: not null } closure) closures.Add(closure);
            if (node is not BirFunctionDeclaration method) return;
            if (method.LocalMethodDefinition is { } identity) owned.Add(identity, method);
            method.LocalMethodDefinition = null;
            method.LocalMethodDefinitionSlot = default;
        });
        // An EventDef or PropertyDef in the new type owns the accessors emitted with that
        // type, unlike a copied body that still calls its original targets.
        foreach (var declaration in events)
        {
            var accessors = declaration.SelectedEventAccessors;
            declaration.SelectedEventAccessors = new(Map(accessors.Add), Map(accessors.Remove), Map(accessors.Raise));
        }
        foreach (var property in properties)
        {
            var accessors = property.SelectedPropertyAccessors;
            property.SelectedPropertyAccessors = new(Map(accessors.Get), Map(accessors.Set));
        }
        foreach (var closure in closures)
            closure.ClosureInvokeDefinition = Map(closure.ClosureInvokeDefinition);
        copies = owned;
        return result;

        MethodDefinitionIdentity Map(MethodDefinitionIdentity identity)
        {
            if (identity == null) return null;
            if (!owned.TryGetValue(identity, out var selected))
                throw new InvalidOperationException("bir2cir: a copied declaration lost its owned method");
            var copy = IdentityOf(selected);
            copy.HostedClosureCaptures = identity.HostedClosureCaptures;
            return copy;
        }
    }

    // The projection owns the decision to replace a declaring application.
    // Bind the corresponding emission occurrence from the copy operation,
    // never from the rewritten type name plus a method spelling.
    internal static TypeNode RelocateExecutableOwner(BirGraphValue use, string field, TypeNode before, TypeNode after,
        IReadOnlyDictionary<MethodDefinitionIdentity, BirFunctionDeclaration> copies)
    {
        if (use.LocalMethodDefinition is not { } original
            || before is not TypeNode.Fqn { DeclarationAssembly: null } source
            || after is not TypeNode.Fqn { DeclarationAssembly: null } destination || source.Name == destination.Name)
            return after;
        var selectedField = use switch {
            BirCallStatic call => call.Owner.HasValue ? "owner" : "calleeOwner",
            BirCallInstance => "ownerType",
            BirConstrainedCall => "iface",
            BirNewDelegate => "calleeOwner",
            BirNewBoundDelegate bound => bound.CalleeOwner.HasValue ? "calleeOwner" : "ownerType",
            BirNewClosure => "closureType",
            _ => null,
        };
        if (field != selectedField) return after;
        if (!copies.TryGetValue(original, out var selected))
            throw new InvalidOperationException($"bir2cir: projected executable owner '{destination.Name}' has no copy of the selected method");
        use.LocalMethodDefinition = IdentityOf(selected);
        return after;
    }

    internal static BirMethodDefinition SelectLocal(BirFunctionDeclaration method, ReferenceMetadataIndex refs)
        => new() {
            LocalMethodDefinition = IdentityOf(method),
            FromHandleRef = ClrMemberReferences.FromMethodHandle(refs),
            Ret = ClrMemberReferences.MethodHandleResult(refs),
        };

    // Compare the exact MethodImpl declaration on this receiver with the
    // generated forwarder. Both delegates denote native ABI methods; a Kotlin
    // callback adapter would change the target under test.
    internal static BirCallInstance UsesForwarder(TypeNode.Fqn self, BirMethodImpl slot,
        BirFunctionDeclaration forwarder, IReadOnlySet<string> localTypes, ReferenceMetadataIndex refs)
    {
        var face = slot.Owner.Value;
        var expected = IdentityOf(forwarder);
        // Both proofs run after physical lowering: Unit is a value here;
        // only a physical void return selects an Action.
        var function = BirTypeLowering.SelectedDelegateCarrier(SignatureValueTypes.Of(slot.Ret.Value),
            slot.Params.Value.Select(SignatureValueTypes.Of).ToArray(), refs);
        var ctor = ClrMemberResolution.DelegateConstructorReference(localTypes, refs, function);
        BirNewBoundDelegate Capture(bool actual) => new() {
            OwnerType = actual ? face : self, CalleeOwner = actual ? face : self,
            Recv = new BirThis(), Method = actual ? slot.Member.Value : forwarder.Name.Value,
            Sig = actual ? slot.Params.Value : forwarder.Params.Value.Select(FunctionSignatureIdentity.SignatureType).ToArray(),
            FuncType = function, DelegateCtorRef = (BirMemberReference)ctor.DeepClone(), Virtual = actual,
            LocalMethodDefinition = actual ? null : expected,
            MemberRef = actual ? SelectedInterfaceDelegateTarget(slot, localTypes, refs) : default,
            SourceClrBoundary = true,
        };
        return ClrMemberResolution.DelegateTargetEquals(localTypes, refs, Capture(false), Capture(true))
            with { ForwarderGuard = new(slot, face, expected) };
    }

    // A probe of an explicit slot is another use of the same interface
    // declaration. Keep the selection if the slot binder already made it.
    internal static OptionalField<BirMemberReference> SelectedInterfaceDelegateTarget(BirMethodImpl slot,
        IReadOnlySet<string> localTypes, ReferenceMetadataIndex refs)
        => slot.MemberRef.HasValue ? (BirMemberReference)slot.MemberRef.Value.DeepClone()
            : slot.SelectedReferenceMethod is { } selected
                ? BirMemberReference.FromPhysical(ClrMemberResolution.NativeInterfaceDeclarationReference(
                    refs, localTypes, selected, (TypeNode.Fqn)slot.Owner.Value, metadataBuild: false))
                : default(OptionalField<BirMemberReference>);

    internal static void BindLocalSlots(IReadOnlyList<BirFileDeclaration> roots, ReferenceMetadataIndex references = null, int firstSlot = 0)
    {
        var declarations = new Dictionary<MethodDefinitionIdentity, (string Owner, BirFunctionDeclaration Method)>();
        var operands = new List<BirGraphValue>();
        var ranges = new List<BirForRange>();
        var runtimeCalls = new List<BirCallStatic>();
        var events = new List<BirClrEventBacking>();
        var properties = new List<BirPropertyDeclaration>();
        foreach (var root in roots) Walk(root, root.FileClass.OrDefault());
        if (runtimeCalls.Count != 0)
        {
            LocalRuntimeStaticCalls.Bind(roots, runtimeCalls, references, (owner, method, selection) => {
                if (!declarations.TryAdd(selection, (owner, method)) &&
                    !ReferenceEquals(declarations[selection].Method, method))
                    throw new InvalidOperationException("bir2cir: a runtime method shares a different MethodDef's identity");
            });
            operands.AddRange(runtimeCalls.Where(call => call.LocalMethodDefinition != null));
        }

        var slots = new Dictionary<MethodDefinitionIdentity, int>();
        int SlotOf(MethodDefinitionIdentity selection, BirGraphValue use)
        {
            if (!declarations.TryGetValue(selection, out var target))
            {
                var detail = use switch {
                    BirCallStatic call => $"{call.Owner.OrDefault() ?? call.CalleeOwner.OrDefault()}.{call.Method.OrDefault()}",
                    BirCallInstance call => $"{call.OwnerType.OrDefault()}.{call.Method.OrDefault()}",
                    BirConstrainedCall call => $"{call.Iface.OrDefault()}.{call.Method.OrDefault()}",
                    BirNewDelegate call => $"{call.CalleeOwner.OrDefault()}.{call.Method.OrDefault()}",
                    BirNewBoundDelegate call => $"{call.CalleeOwner.OrDefault()}.{call.Method.OrDefault()}",
                    BirPropertyDeclaration property => property.Name.OrDefault(),
                    BirMethodImpl implementation => $"{implementation.Owner.OrDefault()}.{implementation.Member.OrDefault()}",
                    _ => null,
                };
                throw new InvalidOperationException($"bir2cir: selected local method definition is not emitted for {use.GetType().Name} {detail}");
            }
            if (!slots.TryGetValue(selection, out var slot))
            {
                slot = firstSlot + slots.Count;
                slots.Add(selection, slot);
                target.Method.LocalMethodDefinitionSlot = slot;
            }
            return slot;
        }
        foreach (var operand in operands)
        {
            var slot = SlotOf(operand.LocalMethodDefinition!, operand);
            switch (operand)
            {
                case BirMethodDefinition definition: definition.LocalMethodDefinitionSlot = slot; break;
                case BirMethodImpl implementation: implementation.LocalMethodDefinitionSlot = slot; break;
                case BirCallStatic call: call.LocalMethodDefinitionSlot = slot; break;
                case BirCallInstance call: call.LocalMethodDefinitionSlot = slot; break;
                case BirConstrainedCall call: call.LocalMethodDefinitionSlot = slot; break;
                case BirNewDelegate direct: direct.LocalMethodDefinitionSlot = slot; break;
                case BirNewBoundDelegate bound: bound.LocalMethodDefinitionSlot = slot; break;
            }
        }
        foreach (var range in ranges)
        {
            var selection = range.SelectedRangeAccessors
                ?? throw new InvalidOperationException("bir2cir: materialized range has no selected accessors");
            range.FirstSlot = SlotOf(selection.First, range);
            range.LastSlot = SlotOf(selection.Last, range);
            range.StepSlot = SlotOf(selection.Step, range);
        }
        foreach (var declaration in events)
        {
            var accessors = declaration.SelectedEventAccessors
                ?? throw new InvalidOperationException("bir2cir: emitted event has no selected accessors");
            declaration.AddSlot = SlotOf(accessors.Add, declaration);
            declaration.RemoveSlot = SlotOf(accessors.Remove, declaration);
            if (accessors.Raise != null) declaration.RaiseSlot = SlotOf(accessors.Raise, declaration);
        }
        foreach (var property in properties)
        {
            var accessors = property.SelectedPropertyAccessors;
            if (accessors == null || (accessors.Get == null && accessors.Set == null))
                throw new InvalidOperationException($"bir2cir: emitted property '{property.Name.OrDefault()}' has no selected accessors");
            if (accessors.Get != null) property.GetSlot = SlotOf(accessors.Get, property);
            if (accessors.Set != null) property.SetSlot = SlotOf(accessors.Set, property);
            property.IndexParameters = default;
        }

        void Walk(BirGraphValue node, string owner)
        {
            if (node is BirForRange { AccessOwner.HasValue: true } range) ranges.Add(range);
            if (node is BirCallStatic { RuntimeStaticSlot: not null } runtimeCall) runtimeCalls.Add(runtimeCall);
            if (node is BirClrEventBacking { K.HasValue: true, K.Value: "clrEventDecl" } declaration) events.Add(declaration);
            if (node is BirPropertyDeclaration property) properties.Add(property);
            if (node is IBirTypeDeclaration type) owner = type.Name.OrDefault() ?? owner;
            if (node.LocalMethodDefinition is { } selection)
            {
                if (node is BirMethodDefinition or BirMethodImpl or BirCallStatic or BirCallInstance or BirConstrainedCall or BirNewDelegate or BirNewBoundDelegate) operands.Add(node);
                if (node is BirFunctionDeclaration method && !declarations.TryAdd(selection, (owner, method)))
                {
                    var prior = declarations[selection];
                    throw new InvalidOperationException("bir2cir: selected local method definition is emitted more than once: "
                        + $"'{prior.Owner}.{prior.Method.Name.OrDefault()}' and '{owner}.{method.Name.OrDefault()}'");
                }
            }
            node.VisitChildren(child => Walk(child, owner));
        }
    }
}
