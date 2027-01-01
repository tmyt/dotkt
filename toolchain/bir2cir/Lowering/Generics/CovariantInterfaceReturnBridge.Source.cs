using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using System.Runtime.CompilerServices;
using Role = DotKt.Bir.NullableRepresentationFrame.Role;

static partial class CovariantInterfaceReturnBridge
{
    internal readonly record struct SourceBridgedSlot(BirFunctionDeclaration Implementation, string Descriptor);
    internal sealed class SourceSlotComparer : IEqualityComparer<SourceBridgedSlot>
    {
        public bool Equals(SourceBridgedSlot left, SourceBridgedSlot right)
            => ReferenceEquals(left.Implementation, right.Implementation) && left.Descriptor == right.Descriptor;
        public int GetHashCode(SourceBridgedSlot value) => HashCode.Combine(
            RuntimeHelpers.GetHashCode(value.Implementation), value.Descriptor);
    }

    readonly record struct SourceForwarderKey(SourceBridgedSlot Shape,
        BirFunctionDeclaration LocalSlot = null, TypeNode.Fqn Application = null);
    sealed class SourceForwarderComparer : IEqualityComparer<SourceForwarderKey>
    {
        static readonly SourceSlotComparer Shapes = new();
        public bool Equals(SourceForwarderKey left, SourceForwarderKey right)
            => Shapes.Equals(left.Shape, right.Shape) && ReferenceEquals(left.LocalSlot, right.LocalSlot)
                && left.Application == right.Application;
        public int GetHashCode(SourceForwarderKey key)
            => HashCode.Combine(Shapes.GetHashCode(key.Shape), RuntimeHelpers.GetHashCode(key.LocalSlot), key.Application);
    }

    sealed class SourceDefinition(BirFileDeclaration file, IBirTypeDeclaration declaration, string carrier)
    {
        internal BirFileDeclaration File => file;
        internal string Carrier => carrier;
        internal IBirTypeDeclaration Declaration => declaration;
        internal string Name => declaration.Name.OrDefault();
        internal string Kind => declaration.Kind.OrDefault();
        internal int Arity { get; } = declaration.TypeParams.OrEmpty().Length;
        internal TypeNode.Fqn[] Interfaces { get; } = declaration.Interfaces.OrEmpty().OfType<TypeNode.Fqn>().ToArray();
        internal BirFunctionDeclaration[] Methods => declaration.Methods.OrEmpty();
        internal readonly List<SourceListGetter> ListGetters = new();
        internal TypeNode[] OwnArguments => Enumerable.Range(0, Arity).Select(index => (TypeNode)new TypeNode.Tv("type", index)).ToArray();
    }

    internal static IReadOnlySet<SourceBridgedSlot> ApplyAll(IReadOnlyList<BirFileDeclaration> roots,
        ReferenceMetadataIndex refs, ValueTypeOracle isValue, GenericRepresentationPolicy representations,
        IReadOnlyDictionary<BirFunctionDeclaration, TypeNode[]> sourceParameters,
        out PendingListGetters listGetters,
        Action<BirFileDeclaration, IBirTypeDeclaration, BirFunctionDeclaration> onMaterialized = null, bool metadataBuild = false,
        IReadOnlyDictionary<string, string> localCarriers = null,
        Func<string, Func<TypeNode, TypeNode, bool>> localInterfaceProjection = null)
    {
        // The late hierarchy is last-declaration-wins, with the actual flat
        // file inventory. Appended adapters do not enter this captured view.
        var definitions = new Dictionary<string, SourceDefinition>(StringComparer.Ordinal);
        foreach (var file in roots)
            foreach (var declaration in file.Types.OrEmpty())
                if (declaration.Name.HasValue) definitions[declaration.Name.Value] = new(file, declaration,
                    localCarriers?.GetValueOrDefault(declaration.Name.Value));
        var bridged = new HashSet<SourceBridgedSlot>(new SourceSlotComparer());
        var hierarchy = new Lazy<Dictionary<string, SupertypeGraph.Def>>(() => SupertypeGraph.CollectSource(roots));
        foreach (var owner in definitions.Values.Where(value => value.Kind is "class" or "interface"))
            ApplySourceOwner(owner, definitions, refs, isValue, representations, sourceParameters, bridged, onMaterialized, metadataBuild,
                hierarchy, localInterfaceProjection?.Invoke(owner.Name));
        listGetters = PublishSourceListGetters(definitions, refs, onMaterialized, metadataBuild);
        return bridged;
    }

    static bool SourceSuspend(BirFunctionDeclaration method) => method.Mods.OrDefault()?.Suspend.OrDefault() == true;
    static TypeNode SourceReturn(BirFunctionDeclaration method) => SourceSuspend(method) ? method.SuspendRet.OrDefault() : method.Ret.OrDefault();
    static TypeNode[] SourceParameterTypes(BirFunctionDeclaration method) => method.Params.OrEmpty().Select(parameter => parameter.Type.OrDefault()).ToArray();

    static void ApplySourceOwner(SourceDefinition owner, IReadOnlyDictionary<string, SourceDefinition> definitions,
        ReferenceMetadataIndex refs, ValueTypeOracle isValue, GenericRepresentationPolicy representations,
        IReadOnlyDictionary<BirFunctionDeclaration, TypeNode[]> sourceParameters, ISet<SourceBridgedSlot> bridged,
        Action<BirFileDeclaration, IBirTypeDeclaration, BirFunctionDeclaration> onMaterialized, bool metadataBuild,
        Lazy<Dictionary<string, SupertypeGraph.Def>> hierarchy, Func<TypeNode, TypeNode, bool> selectedInterfaceProjection)
    {
        if (!owner.Declaration.Methods.HasValue) return;
        var bridges = new Dictionary<SourceForwarderKey, BirFunctionDeclaration>(new SourceForwarderComparer());
        var ordinal = 0;
        var mapping = new Lazy<NullableRepresentationTypes>(() => SourceNativeSlotMapping(owner, definitions, refs, representations));
        bool RepresentsSelectedApplication(TypeNode selected, TypeNode physical)
        {
            if (selectedInterfaceProjection?.Invoke(selected, physical) == true) return true;
            if (refs == null || physical is not TypeNode.Fqn application) return false;
            var mapped = mapping.Value.Slot(selected);
            return SupertypeGraph.SameLocalApplication(mapped, application)
                || selectedInterfaceProjection?.Invoke(mapped, application) == true;
        }
        foreach (var application in ReachableSourceInterfaces(owner, definitions))
        {
            if (!definitions.TryGetValue(application.Name, out var declaration) || declaration.Kind != "interface") continue;
            var arguments = EffectiveArgs(application, declaration.Arity);
            if (arguments == null) continue;
            foreach (var slot in declaration.Methods)
            {
                if (slot.Static.OrDefault() || slot.PhysicalSlotBridge.OrDefault() || !slot.Name.HasValue || !slot.Params.HasValue) continue;
                var slotId = slot.DeclarationId.OrDefault();
                // A retained abstract fake override owns a CLR slot but not
                // a Kotlin declaration. Its selected lineage identifies the
                // MethodDef in this owner, just as it does across assemblies.
                var inheritedIds = slotId == null && slot.FakeOverride.OrDefault() && slot.Abstract.OrDefault()
                    ? RoundtripMetadata.SelectedOverrideIds(slot).ToHashSet(StringComparer.Ordinal) : null;
                if (slotId == null && inheritedIds is not { Count: > 0 }) continue;
                bool SelectsSlot(BirOverride edge)
                    => slotId != null
                        ? SupertypeGraph.SelectsLocalMethodSlot(edge, slotId, application, RepresentsSelectedApplication)
                        : !edge.DeclarationId.HasValue && !edge.PhysicalDeclarationId.HasValue
                            && RoundtripMetadata.InheritedKotlinTargetIds(edge) is { Length: > 0 } targets
                            && SupertypeGraph.SelectsLocalApplication(edge, application, RepresentsSelectedApplication)
                            && inheritedIds.SetEquals(targets);
                var suspend = SourceSuspend(slot);
                var arity = slot.TypeParams.OrEmpty().Length;
                var slotParameters = SourceParameterTypes(slot).Select(type => type == null ? null : SupertypeGraph.SubstOwnerTvs(type, arguments)).ToArray();
                var slotReturnOriginal = SourceReturn(slot);
                var slotReturn = slotReturnOriginal == null ? null : SupertypeGraph.SubstOwnerTvs(slotReturnOriginal, arguments);
                if (slotParameters.Any(type => type == null) || slotReturn == null) continue;
                var valueReturn = IsUnit(slotReturn) && (!IsUnit(slotReturnOriginal) || slot.DotktValueReturn.OrDefault());
                KotlinPropertyAccessors.TryIdentity(slot, out var property, out var accessor);
                var candidates = owner.Methods.Where(method => !method.Static.OrDefault()
                    && !(owner.Kind == "interface" && method.Abstract.OrDefault()) && !method.PhysicalSlotBridge.OrDefault()
                    && method.DeclarationId.HasValue && SourceSuspend(method) == suspend
                    && (slotId != null && application.Args is not { Length: > 0 }
                            && method.SignatureOverrideDeclarations.OrEmpty().Contains(slotId)
                        || method.Overrides.OrEmpty().Any(SelectsSlot))
                    && SourceArity(method) == SourceArity(slot)
                    && method.Params.HasValue && ParametersEqual(SourceParameterTypes(method), slotParameters, owner.OwnArguments)).ToArray();
                if (candidates.Length != 1) continue;
                var implementation = candidates[0];
                if (SourceReturn(implementation) is not { } implementationReturn) continue;
                implementationReturn = SupertypeGraph.SubstOwnerTvs(implementationReturn, owner.OwnArguments);
                if (implementation.TypeParams.OrEmpty().Length == arity &&
                    (implementationReturn == slotReturn || KotlinOverrideSlotBridge.IsErasureDivergence(slotReturn, implementationReturn))) continue;
                // The slot is a declaration signature, not the storage type of its arguments.
                // Allocate any function discriminator in the declaration's open frame before closing it.
                var signature = slot.Params.Value.Select(FunctionSignatureIdentity.SignatureType)
                    .Select(parameter => SupertypeGraph.SubstOwnerTvs(parameter, arguments)).ToArray();
                var shape = SourceBridgeKey(implementation, arity,
                    KotlinOverrideSlotBridge.MethodTypeParameterShapeKey(slot.TypeParams.OrDefault(), arguments),
                    signature, slotReturn, valueReturn, refs, isValue);
                // Local parameters can acquire different modifiers when their open declarations
                // are sealed. Until then the selected MethodDef and its application own the
                // signature; a matching value shape cannot make two such slots share a body.
                var key = signature.Length == 0 ? new SourceForwarderKey(shape)
                    : new SourceForwarderKey(shape, slot, application);
                if (!bridges.TryGetValue(key, out var bridge))
                {
                    var logicalResult = suspend ? SupertypeGraph.SubstOwnerTvs(slot.SuspendResult.OrDefault()
                        ?? throw new InvalidOperationException($"suspend declaration '{slot.Name.OrDefault()}' has no preserved logical result"), arguments) : null;
                    bridge = BuildSourceBridge(owner, implementation, slotParameters, slotReturn, logicalResult,
                        $"dotkt$covar${SafeName(slot.Name.Value)}${ordinal++}", valueReturn,
                        KotlinOverrideSlotBridge.SubstituteOwnerTypeParameterConstraints(slot.TypeParams.OrDefault(), arguments),
                        slot.NullableRepresentationFrame.OrDefault(), refs, onMaterialized, signature);
                    bridges[key] = bridge;
                    PublishSourceBridge(owner, bridge, onMaterialized);
                    AssociateSourceProperty(owner, bridge, implementation, property, accessor, slotParameters, slotReturn);
                }
                var descriptor = SourceDescriptor(application, slot.Name.Value,
                    arity, signature, slotReturn, KotlinOverrideSlotBridge.SubstituteOwnerTypeParameterConstraints(
                        slot.TypeParams.OrDefault(), arguments), valueReturn);
                if (slotId != null) descriptor.LocalOverrideTarget = slotId;
                else descriptor.LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(slot);
                KotlinOverrideSlotBridge.AddSourceImpl(bridge, descriptor, true);
                RecordSourceListGetter(owner, implementation, bridge,
                    SourceListGet(slot.DeclarationId.OrDefault(), declaration.Name, slot.Name.Value, "method"), metadataBuild);
                bridged.Add(new(implementation, DescriptorKey(application, slot.Name.Value, arity, slotParameters, slotReturn, refs, isValue)));
            }
        }
        ApplySourceReferenced(owner, definitions, refs, isValue, mapping, sourceParameters,
            bridges, bridged, ref ordinal, onMaterialized, metadataBuild, hierarchy);
    }

    static void PublishSourceBridge(SourceDefinition owner, BirFunctionDeclaration bridge,
        Action<BirFileDeclaration, IBirTypeDeclaration, BirFunctionDeclaration> onMaterialized)
    {
        owner.Declaration.Methods = owner.Methods.Append(bridge).ToArray();
        onMaterialized?.Invoke(owner.File, owner.Declaration, bridge);
    }

    static void AssociateSourceProperty(SourceDefinition owner, BirFunctionDeclaration bridge,
        BirFunctionDeclaration implementation, string property, string accessor, TypeNode[] parameters, TypeNode result)
    {
        if (property == null) return;
        var association = implementation.PropertyAssociation.OrDefault();
        if (owner.Kind == "interface") KotlinPropertyAccessors.MarkExactInterfaceBridgeProperty(bridge, property, accessor, association);
        else KotlinPropertyAccessors.AssociateBridgeProperty(owner.Declaration, bridge, property, accessor, association, parameters, result);
    }

    static void ApplySourceReferenced(SourceDefinition owner, IReadOnlyDictionary<string, SourceDefinition> definitions,
        ReferenceMetadataIndex refs, ValueTypeOracle isValue, Lazy<NullableRepresentationTypes> mapping,
        IReadOnlyDictionary<BirFunctionDeclaration, TypeNode[]> sourceParameters,
        Dictionary<SourceForwarderKey, BirFunctionDeclaration> bridges, ISet<SourceBridgedSlot> bridged, ref int ordinal,
        Action<BirFileDeclaration, IBirTypeDeclaration, BirFunctionDeclaration> onMaterialized, bool metadataBuild,
        Lazy<Dictionary<string, SupertypeGraph.Def>> hierarchy)
    {
        if (refs == null) return;
        var ownArguments = owner.OwnArguments;
        foreach (var implementation in owner.Methods.ToArray())
        {
            if (implementation.Static.OrDefault() || owner.Kind == "interface" && implementation.Abstract.OrDefault()
                || implementation.PhysicalSlotBridge.OrDefault() || !implementation.Name.HasValue || !implementation.Params.HasValue
                || !implementation.Overrides.HasValue || SourceReturn(implementation) is not { } implementationReturnOriginal) continue;
            var parameters = sourceParameters.TryGetValue(implementation, out var captured)
                ? captured : SourceParameterTypes(implementation);
            if (parameters.Length != implementation.Params.Value.Length || parameters.Any(type => type == null)) continue;
            var sourceArity = SourceArity(implementation);
            var suspend = SourceSuspend(implementation);
            foreach (var edge in implementation.Overrides.Value)
            {
                if (edge.Owner.OrDefault() is not TypeNode.Fqn semanticOwner
                    || semanticOwner.DeclarationAssembly == null && definitions.ContainsKey(semanticOwner.Name)
                    || !edge.Member.HasValue) continue;
                // A native override edge already selects a MethodDef. The final slot pass
                // closes that declaration in the reached CLR frame. Looking it up by Kotlin
                // shape here can reserve a bridge whose result is then projected as a value.
                if (semanticOwner.Assembly != null && edge.NativeMethodKey.HasValue) continue;
                // Native metadata MethodImpls have no forwarding body; the final slot pass binds
                // them in the emitted owner's frame, including a covariant return.
                if (metadataBuild && !refs.HasDotKtOwner(semanticOwner)) continue;
                var sourceMember = edge.Member.Value;
                var projectedOwner = BirTypeLowering.LowerPhysicalType(mapping.Value.Slot(semanticOwner),
                    SlotProjection(refs, isValue),
                    typeArg: false) as TypeNode.Fqn;
                if (projectedOwner == null || !refs.TryReferenceTypeShape(projectedOwner, out var ownerArity, out var kind, out _, out _)
                    || kind != "interface") continue;
                var physicalArguments = projectedOwner.Args ?? Array.Empty<TypeNode>();
                if (ownerArity != physicalArguments.Length) continue;
                var accessor = edge.Kind.OrDefault() switch { "getter" => "get", "setter" => "set", _ => null };
                if (accessor == "set") continue;
                var selectedId = edge.PhysicalDeclarationId.OrDefault() ?? edge.DeclarationId.OrDefault()
                    ?? refs.PublishedInheritedProjection(semanticOwner, edge);
                // Only a selected declaration names a slot. An inherited view on an aliased owner declares nothing of
                // its own: each Kotlin declaration it reaches selects its slot in that declaration's own frame, and the
                // alias face supplies the CLR member. Any other view without a selected declaration selects nothing.
                (TypeNode.Fqn Frame, string Id)[] selections = selectedId != null ? [(semanticOwner, selectedId)]
                    : edge.NativeMethodKey.HasValue || !refs.IsAliasedOwner(semanticOwner) ? []
                    : edge.InheritedTargets.OrEmpty()
                        .Where(target => target.DeclarationId.HasValue && target.Owner.OrDefault() is TypeNode.Fqn)
                        .Select(target => ((TypeNode.Fqn)target.Owner.Value, target.DeclarationId.Value)).ToArray();
                foreach (var (frame, frameId) in selections)
                {
                    var declarationArguments = frame == semanticOwner ? null
                        : (BirTypeLowering.LowerPhysicalType(mapping.Value.Slot(frame),
                            SlotProjection(refs, isValue), typeArg: false) as TypeNode.Fqn)?.Args ?? [];
                    // This is the actual post-erasure selector, not the earlier
                    // semantic-constraint declaration-materialization overload.
                    if (!refs.TrySelectedOverrideDeclaration(frame, sourceMember, accessor, sourceArity,
                            frame.Args ?? [], KotlinOverrideSlotBridge.MethodTypeParameterShapeKey(
                                implementation.TypeParams.OrDefault(), ownArguments, refs.PhysicalConstraintType),
                            suspend, out var declaration, semanticConstraints: false,
                            selectedDeclarationId: frameId,
                            physicalValueSignature: true, useSourceArity: true)) continue;
                    var arity = declaration.TypeParams?.Length ?? 0;
                    // A projected Kotlin interface can expose a nonvirtual
                    // facade over its actual virtual entry. A MethodImpl cannot
                    // target that facade; the projected callable owns the slot.
                    if (!declaration.IsOverridable) continue;
                    var alias = refs.IsAliasedOwner(semanticOwner);
                    var selectedMethod = declaration.PhysicalDeclaration;
                    var descriptorOwner = projectedOwner;
                    if (!alias)
                    {
                        if (refs.BindNativeInterfaceSlot(projectedOwner, selectedMethod) is not { } selected) continue;
                        descriptorOwner = selected.Owner.Owner;
                        physicalArguments = descriptorOwner.Args ?? [];
                    }
                    var declarationParameters = declaration.TypeParams;
                    var frameArguments = declarationArguments ?? physicalArguments;
                    var slotParameters = declaration.PhysicalParameters.Select(type => SupertypeGraph.SubstOwnerTvs(type, frameArguments)).ToArray();
                    var declaredReturn = declaration.PhysicalReturn;
                    var returnsValue = declaration.ReturnsValue;
                    if (suspend)
                    {
                        // The selected hot MethodDef owns its invariant completion ABI;
                        // The logical suspend result describes the source result, not its CLR slot.
                        if (declaredReturn is not TypeNode.Fqn task || !SuspendColdLowering.ReturnsSuspendTask(refs, declaration))
                            throw new InvalidOperationException($"Selected suspend declaration '{semanticOwner.Name}.{sourceMember}' does not return Task");
                        returnsValue = task.Args is { Length: 1 };
                        declaredReturn = returnsValue ? task.Args[0] : new TypeNode.Fqn("kotlin.Unit");
                    }
                    var slotReturn = SupertypeGraph.SubstOwnerTvs(declaredReturn, frameArguments);
                    var logicalResult = suspend ? SupertypeGraph.SubstOwnerTvs(declaration.Return, frame.Args ?? []) : null;
                    var valueReturn = IsUnit(slotReturn) && returnsValue;
                    var descriptorMember = declaration.PhysicalMember;
                    if (alias)
                    {
                        var context = SlotProjection(refs, isValue);
                        if (accessor != null)
                        {
                            if (!refs.TrySelectedNullableDeclaration(frame, frameId, accessor, false,
                                    parameters.Length, arity, out var selectedAccessor)) continue;
                            selectedMethod = refs.SelectAliasedPropertyOverride(semanticOwner, descriptorOwner, selectedAccessor,
                                out descriptorOwner, out _, declaringArguments: frame.Args);
                            if (selectedMethod == null) continue;
                            descriptorMember = selectedMethod.Name;
                            var signature = refs.LinkMethodSignature(selectedMethod, required: true);
                            slotParameters = signature.Parameters.Select(parameter => SupertypeGraph.SubstOwnerTvs(
                                SignatureValueTypes.Of(parameter), descriptorOwner.Args ?? [])).ToArray();
                            slotReturn = SupertypeGraph.SubstOwnerTvs(signature.Return, descriptorOwner.Args ?? []);
                        }
                        else
                        {
                            // The selected declaration's own binding names the aliased CLR member.
                            if (refs.TryDeclarationClrBinding(edge.DeclarationId.OrDefault() ?? frameId, frame, out var binding)
                                && binding.Intrinsic != null)
                                descriptorMember = binding.Intrinsic;
                            var comparable = slotParameters.Select(type => BirTypeLowering.LowerPhysicalType(type, context, typeArg: false)).ToArray();
                            selectedMethod = ClrMemberResolution.ResolveAliasedInterfaceMethodByShape(null, refs, descriptorOwner, descriptorMember, arity,
                                comparable, declarationParameters == null ? null : KotlinOverrideSlotBridge.MethodTypeParameterShapeKey(
                                    declarationParameters, frameArguments, refs.WitnessConstraintKey), out descriptorOwner, out descriptorMember,
                                out slotParameters, out slotReturn);
                            if (selectedMethod == null) continue;
                        }
                        // Alias binding selected the CLR declaration and its
                        // application together; retain its scope for emission.
                        descriptorOwner = ReferenceMetadataIndex.ClrDefinitionType(selectedMethod.DeclaringType)
                            with { Args = descriptorOwner.Args };
                        var referenceReturn = SupertypeGraph.SubstOwnerTvs(declaration.PhysicalReturn, frameArguments);
                        if (!BirTypeLowering.SamePhysicalSlotType(referenceReturn, slotReturn, context,
                            returnPosition: true, compareSlotOwners: true)) continue;
                    }
                    if (slotParameters.Any(type => type == null) || slotReturn == null
                        || !ParametersPhysicallyEqual(SourceParameterTypes(implementation), slotParameters, ownArguments, refs, isValue)) continue;
                    // Compare the two Task entries. The implementation may deliberately
                    // resume Kotlin callers with a different (unwrapped) representation.
                    var implementationReturn = SupertypeGraph.SubstOwnerTvs(suspend
                        ? implementation.SuspendTaskResult.OrDefault() ?? implementationReturnOriginal
                        : implementationReturnOriginal, ownArguments);
                    if (implementation.TypeParams.OrEmpty().Length == arity &&
                        (implementationReturn == slotReturn || BirTypeLowering.SamePhysicalSlotType(slotReturn,
                        implementationReturn,
                        SlotProjection(refs, isValue),
                        returnPosition: true,
                        leftReturnsValue: returnsValue,
                        compareSlotOwners: true)
                        || KotlinOverrideSlotBridge.IsErasureDivergence(slotReturn, implementationReturn,
                            suspend ? declaration.Return : refs.DeclarationSourceReturn(frameId) ?? declaration.Return))) continue;
                    TypeNode Physical(TypeNode type) => BirTypeLowering.LowerPhysicalType(type, SlotProjection(refs, isValue), typeArg: false);
                    if (owner.Kind == "class" && hierarchy.Value.TryGetValue(owner.Name, out var cls)
                        && KotlinOverrideSlotBridge.HasNativeBaseMapping(cls, hierarchy.Value, refs, Physical,
                            descriptorOwner, selectedMethod, explicitOnly: true)
                        && !KotlinOverrideSlotBridge.ReachesFromDeclaredPhysicalInterface(KotlinOverrideSlotBridge.DeclaredFaces(cls, owner.Carrier), descriptorOwner,
                            hierarchy.Value, refs, isValue, null)) continue;
                    var slotSignature = refs.EmittedMethodSignature(selectedMethod).Parameters
                        .Select(type => SupertypeGraph.SubstOwnerTvs(type, descriptorOwner.Args ?? [])).ToArray();
                    var key = new SourceForwarderKey(SourceBridgeKey(implementation, arity,
                        KotlinOverrideSlotBridge.MethodTypeParameterShapeKey(declarationParameters, frameArguments),
                        slotSignature, slotReturn, valueReturn, refs, isValue));
                    if (!bridges.TryGetValue(key, out var bridge))
                    {
                        bridge = BuildSourceBridge(owner, implementation, slotSignature, slotReturn, logicalResult,
                            $"dotkt$covar${SafeName(implementation.Name.Value)}${ordinal++}", valueReturn,
                            KotlinOverrideSlotBridge.SubstituteOwnerTypeParameterConstraints(declarationParameters, frameArguments),
                            declaration.NullableFrame, refs, onMaterialized);
                        bridges[key] = bridge;
                        PublishSourceBridge(owner, bridge, onMaterialized);
                        AssociateSourceProperty(owner, bridge, implementation, accessor == null ? null : sourceMember, accessor, slotParameters, slotReturn);
                    }
                    var descriptor = SourceDescriptor(descriptorOwner, descriptorMember, arity, slotSignature, slotReturn,
                        KotlinOverrideSlotBridge.SubstituteOwnerTypeParameterConstraints(declarationParameters, frameArguments), valueReturn);
                    descriptor.SelectedReferenceMethod = selectedMethod;
                    KotlinOverrideSlotBridge.AddSourceImpl(bridge, descriptor, true);
                    RecordSourceListGetter(owner, implementation, bridge, SourceListGet(edge), metadataBuild);
                    bridged.Add(new(implementation, DescriptorKey(descriptorOwner, descriptorMember, arity, slotParameters, slotReturn, refs, isValue)));
                }
            }
        }
    }

    static NullableRepresentationTypes SourceNativeSlotMapping(SourceDefinition owner,
        IReadOnlyDictionary<string, SourceDefinition> definitions, ReferenceMetadataIndex refs, GenericRepresentationPolicy representations)
    {
        var frames = new SpellingOverlay<NullableRepresentationFrame>(refs.Vocabulary.NullableFrames);
        foreach (var declaration in definitions.Values)
            if (NullableRepresentationViews.TypeFacts((BirGraphValue)declaration.Declaration)?.NullableFrame is { } frame)
                frames[declaration.Name] = frame;
        return new NullableRepresentationTypes(NullableRepresentationViews.TypeFacts((BirGraphValue)owner.Declaration)?.NullableFrame,
            null, frames, policy: representations);
    }

    static SourceBridgedSlot SourceBridgeKey(BirFunctionDeclaration implementation, int arity, string constraints, TypeNode[] parameters,
        TypeNode result, bool valueReturn, ReferenceMetadataIndex refs, ValueTypeOracle isValue)
        => new(implementation, arity + "<" + constraints + ">(" + string.Join(",", parameters.Select(type =>
            ReferencedPhysicalTypeKey(type, refs, isValue))) + ")->" + ReferencedPhysicalTypeKey(result, refs, isValue)
            + (valueReturn ? "[value-return]" : ""));

    static int SourceArity(BirFunctionDeclaration method) =>
        method.NullableRepresentationFrame.OrDefault()?.SourceArity ?? method.TypeParams.OrEmpty().Length;

    static BirFunctionDeclaration BuildSourceBridge(SourceDefinition owner, BirFunctionDeclaration implementation,
        TypeNode[] parameters, TypeNode result, TypeNode logicalResult, string name, bool valueReturn,
        BirTypeParameter[] slotParameters, NullableRepresentationFrame slotFrame, ReferenceMetadataIndex refs,
        Action<BirFileDeclaration, IBirTypeDeclaration, BirFunctionDeclaration> onMaterialized, TypeNode[] signature = null)
    {
        var source = implementation.Params.OrEmpty();
        var bridgeParameters = parameters.Select((type, index) => {
            var parameter = new BirParameter { Name = source[index].Name.OrDefault() ?? "p" + index,
                Type = BirGraphValue.CopyType(type) };
            // State-machine spills consume the value type, not the slot's function discriminator.
            if (signature?[index] is TypeNode.Mod { Req: false } discriminator && signature[index] != type)
                parameter.FunctionSignatureType = BirGraphValue.CopyType(discriminator.M);
            return parameter;
        }).ToArray();
        var ownerArguments = owner.OwnArguments;
        var ownerType = new TypeNode.Fqn(owner.Name, ownerArguments.Length == 0 ? null : ownerArguments);
        var call = ClrMemberResolution.LocalForwardingCall(
            ownerType, implementation, virtualDispatch: true,
            bridgeParameters.Select(parameter => (IBirExpression)new BirLocal { Binding = parameter.Binding }).ToArray(),
            source.Select(FunctionSignatureIdentity.SignatureType).ToArray(), BirGraphValue.CopyType(implementation.Ret.OrDefault())) with {
                _exactExistentialBridgeOwnerCall = true, DynRet = BirGraphValue.CopyType(implementation.Ret.OrDefault()),
            };
        if (SourceSuspend(implementation)) call.SuspendCall = true;
        // The MethodImpl owns the slot's exact frame. Only the forwarding
        // call closes the narrower implementation in that frame.
        var target = implementation.NullableRepresentationFrame.OrDefault();
        var arguments = new TypeNode[implementation.TypeParams.OrEmpty().Length];
        var missing = new Dictionary<NullableRepresentationFrame.Slot, List<int>>();
        for (var i = 0; i < arguments.Length; ++i)
        {
            var slot = target?.PhysicalSlot(i) ?? new NullableRepresentationFrame.Slot(i, Role.Ordinary);
            var role = slot.Representation;
            if (role == Role.Storage && slotFrame?.StorageIndices.Contains(slot.SourceIndex) != true) role = Role.Ordinary;
            if (role == Role.NullableStorage && slotFrame?.NullableStorageIndices.Contains(slot.SourceIndex) != true) role = Role.Nullable;
            var variable = new TypeNode.Tv("method", slot.SourceIndex);
            var key = new NullableRepresentationFrame.Slot(slot.SourceIndex, role);
            if (role == Role.Ordinary || slotFrame?.Companions.Contains(key) == true)
                arguments[i] = slotFrame?.Variable(variable, role) ?? variable;
            else
            {
                if (!missing.TryGetValue(key, out var indices)) missing[key] = indices = [];
                indices.Add(i);
            }
        }
        // Stage one dynamic choice per method. Nesting both continuations in
        // the same body would duplicate the remaining call tree at every step.
        var choices = missing.ToArray();
        var arity = slotParameters?.Length ?? 0;
        var directFrame = choices.Length == 0 && arity == arguments.Length
            && arguments.Select((argument, index) => argument is TypeNode.Tv { Scope: "method" } variable && variable.I == index).All(direct => direct);
        IBirExpression Forward(int step)
        {
            if (step == choices.Length)
            {
                if (!implementation.TypeParams.HasValue) return call;
                var closed = choices.Length == 0 ? call : (BirCallInstance)call.DeepClone();
                closed.TypeArgs = arguments.ToArray();
                closed.DynRet = FBoundStarProjectionErasure.SubstituteMethodTypeArguments(call.DynRet.Value, arguments);
                return closed;
            }
            var (slot, positions) = choices[step];
            var ordinary = new TypeNode.Tv("method", slotFrame?.SourcePosition(slot.SourceIndex) ?? slot.SourceIndex);
            if (step + 1 == choices.Length)
                return NullableBodyDispatch.SelectRepresentation(refs, slot.Representation, ordinary, result, chosen => {
                    foreach (var index in positions) arguments[index] = chosen;
                    return Forward(step + 1);
                });

            foreach (var index in positions) arguments[index] = new TypeNode.Tv("method", arity + step);
            var helperName = Fresh(name + "$arg" + step, owner.Methods.Select(m => m.Name.OrDefault()));
            var helper = new BirFunctionDeclaration {
                Name = helperName, Vis = "private", Generated = true, Static = false, Virtual = false,
                Abstract = false, Override = false, Attrs = Array.Empty<BirAttribute>(),
                DeclarationId = DeclarationIdentityBinding.PhysicalOnlyId(implementation.DeclarationId.Value, helperName),
                Params = bridgeParameters.Select(p => (BirParameter)p.DeepClone()).ToArray(), Ret = result,
                TypeParams = (slotParameters ?? []).Select(p => (BirTypeParameter)p.DeepClone())
                    .Concat(Enumerable.Range(0, step + 1).Select(i => new BirTypeParameter { Name = "$arg" + i })).ToArray(),
                Body = new IBirStatement[] { new BirReturn { Value = OptionalField<IBirExpression>.Of(Forward(step + 1)) } },
            };
            // Each nullable argument is either V itself or object. Preserve
            // the same V : nullable-V proof as the callee's generic frame.
            for (int i = 0; i <= step; ++i)
            {
                var witness = choices[i].Key;
                if (witness.Representation != Role.Nullable) continue;
                var row = helper.TypeParams.Value[slotFrame?.SourcePosition(witness.SourceIndex) ?? witness.SourceIndex];
                row.Constraints = row.Constraints.OrEmpty().Append(new TypeNode.Tv("method", arity + i)).ToArray();
            }
            if (SourceSuspend(implementation))
            {
                helper.Mods = new BirModifiers { Suspend = true };
                helper.SuspendRet = result;
                helper.SuspendResult = logicalResult;
            }
            helper = MaterializedExecutable.NormalizeSource(helper);
            PublishSourceBridge(owner, helper, onMaterialized);
            return NullableBodyDispatch.SelectRepresentation(refs, slot.Representation, ordinary, result, chosen => {
                var next = ClrMemberResolution.LocalForwardingCall(ownerType, helper, false,
                    bridgeParameters.Select(p => (IBirExpression)new BirLocal { Binding = p.Binding }).ToArray(),
                    bridgeParameters.Select(FunctionSignatureIdentity.SignatureType).ToArray(), result);
                next.TypeArgs = Enumerable.Range(0, arity + step).Select(i => (TypeNode)new TypeNode.Tv("method", i)).Append(chosen).ToArray();
                if (SourceSuspend(implementation)) next.SuspendCall = true;
                return next;
            });
        }
        var bridge = new BirFunctionDeclaration { Name = name, Static = false, Override = false, Virtual = true,
            Abstract = false, Vis = "private", Generated = true, Params = bridgeParameters,
            Ret = BirGraphValue.CopyType(result), Body = new IBirStatement[] { new BirReturn { Value = OptionalField<IBirExpression>.Of(Forward(0)) } },
            Attrs = Array.Empty<BirAttribute>(), PhysicalSlotBridge = true,
            OverrideAdapterGroup = new KotlinOverrideSlotBridge.OverrideAdapterOrigin(implementation.DeclarationId.OrDefault()) {
                DirectCovariantTarget = directFrame ? call.LocalMethodDefinition : null,
                HostedDefinition = HostedDefinitionOrigins.SelectedSource(implementation, implementation.DeclarationId.OrDefault()) is { } origin
                    ? (origin, "CovariantReturnBridge") : null,
            },
            ClrInterfaceImpls = Array.Empty<BirMethodImpl>() };
        if (valueReturn) bridge.DotktValueReturn = true;
        if (owner.Kind == "interface") bridge.ClrInterfaceSlotBridge = true;
        if (SourceSuspend(implementation))
        {
            bridge.Mods = new BirModifiers { Suspend = true };
            bridge.SuspendRet = BirGraphValue.CopyType(result);
            bridge.SuspendResult = BirGraphValue.CopyType(logicalResult
                ?? throw new InvalidOperationException("suspend covariant bridge has no logical slot result"));
        }
        if (slotParameters != null) bridge.TypeParams = slotParameters;
        return MaterializedExecutable.NormalizeSource(bridge);
    }

    static BirMethodImpl SourceDescriptor(TypeNode.Fqn owner, string member, int arity, TypeNode[] parameters,
        TypeNode result, BirTypeParameter[] typeParameters, bool valueReturn)
    {
        var descriptor = new BirMethodImpl { Owner = BirGraphValue.CopyType(owner), Member = member, Arity = arity,
            Params = parameters.Select(BirGraphValue.CopyType).ToArray(), Ret = BirGraphValue.CopyType(result) };
        if (valueReturn) descriptor.DotktValueReturn = true;
        if (typeParameters != null) descriptor.TypeParams = typeParameters.Select(parameter => (BirTypeParameter)parameter.DeepClone()).ToArray();
        return descriptor;
    }

    static IEnumerable<TypeNode.Fqn> ReachableSourceInterfaces(SourceDefinition owner,
        IReadOnlyDictionary<string, SourceDefinition> definitions)
    {
        var queue = new Queue<TypeNode.Fqn>(owner.Interfaces);
        var seen = new HashSet<TypeNode.Fqn>();
        while (queue.TryDequeue(out var application))
        {
            if (application.DeclarationAssembly != null || !seen.Add(application)) continue;
            yield return application;
            if (!definitions.TryGetValue(application.Name, out var declaration)) continue;
            var arguments = EffectiveArgs(application, declaration.Arity);
            if (arguments == null) continue;
            foreach (var parent in declaration.Interfaces) queue.Enqueue((TypeNode.Fqn)SupertypeGraph.SubstOwnerTvs(parent, arguments));
        }
    }

}
