using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class CovariantInterfaceReturnBridge
{
    internal readonly record struct SourceBridgedSlot(BirFunctionDeclaration Implementation, string Descriptor);
    internal sealed class SourceSlotComparer : IEqualityComparer<SourceBridgedSlot>
    {
        public bool Equals(SourceBridgedSlot left, SourceBridgedSlot right)
            => ReferenceEquals(left.Implementation, right.Implementation) && left.Descriptor == right.Descriptor;
        public int GetHashCode(SourceBridgedSlot value) => HashCode.Combine(
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(value.Implementation), value.Descriptor);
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
        var bridges = new Dictionary<SourceBridgedSlot, BirFunctionDeclaration>(new SourceSlotComparer());
        var ordinal = 0;
        var mapping = new Lazy<NullableRepresentationTypes>(() => SourceNativeSlotMapping(owner, definitions, refs, isValue, representations));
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
                    && method.TypeParams.OrEmpty().Length == arity
                    && KotlinOverrideSlotBridge.SameSourceMethodTypeParameterShape(slot.TypeParams.OrDefault(),
                        method.TypeParams.OrDefault(), arguments, owner.OwnArguments)
                    && method.Params.HasValue && ParametersEqual(SourceParameterTypes(method), slotParameters, owner.OwnArguments)).ToArray();
                if (candidates.Length != 1) continue;
                var implementation = candidates[0];
                if (SourceReturn(implementation) is not { } implementationReturn) continue;
                implementationReturn = SupertypeGraph.SubstOwnerTvs(implementationReturn, owner.OwnArguments);
                if (implementationReturn == slotReturn || KotlinOverrideSlotBridge.IsErasureDivergence(slotReturn, implementationReturn)) continue;
                // The slot is a declaration signature, not the storage type of its arguments.
                // Allocate any function discriminator in the declaration's open frame before closing it.
                var signature = slot.Params.Value.Select(FunctionSignatureIdentity.SignatureType)
                    .Select(parameter => SupertypeGraph.SubstOwnerTvs(parameter, arguments)).ToArray();
                var key = SourceBridgeKey(implementation, arity,
                    KotlinOverrideSlotBridge.MethodTypeParameterShapeKey(slot.TypeParams.OrDefault(), arguments),
                    signature, slotReturn, valueReturn, refs, isValue);
                if (!bridges.TryGetValue(key, out var bridge))
                {
                    var logicalResult = suspend ? SupertypeGraph.SubstOwnerTvs(slot.SuspendResult.OrDefault()
                        ?? throw new InvalidOperationException($"suspend declaration '{slot.Name.OrDefault()}' has no preserved logical result"), arguments) : null;
                    bridge = BuildSourceBridge(owner, implementation, slotParameters, slotReturn, logicalResult,
                        $"dotkt$covar${SafeName(slot.Name.Value)}${ordinal++}", valueReturn, signature);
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
        Dictionary<SourceBridgedSlot, BirFunctionDeclaration> bridges, ISet<SourceBridgedSlot> bridged, ref int ordinal,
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
            var arity = implementation.TypeParams.OrEmpty().Length;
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
                if (metadataBuild && !refs.HasDotKtOwner(semanticOwner.Name)) continue;
                var sourceMember = edge.Member.Value;
                var projectedOwner = BirTypeLowering.LowerPhysicalType(mapping.Value.Slot(semanticOwner),
                    new BirTypeLowering.PhysicalTypeContext(refs, isValue: isValue),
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
                            new BirTypeLowering.PhysicalTypeContext(refs, isValue: isValue), typeArg: false) as TypeNode.Fqn)?.Args ?? [];
                    // This is the actual post-erasure selector, not the earlier
                    // semantic-constraint declaration-materialization overload.
                    if (!refs.TrySelectedOverrideDeclaration(frame, sourceMember, accessor, arity,
                            frame.Args ?? [], KotlinOverrideSlotBridge.MethodTypeParameterShapeKey(
                                implementation.TypeParams.OrDefault(), ownArguments, refs.PhysicalConstraintType),
                            suspend, out var declaration, semanticConstraints: false,
                            selectedDeclarationId: frameId,
                            physicalValueSignature: true)) continue;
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
                        if (declaredReturn is not TypeNode.Fqn task ||
                            ReferenceMetadataReader.StripGenericArity(task.Name) != "System.Threading.Tasks.Task")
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
                        var context = new BirTypeLowering.PhysicalTypeContext(refs, isValue: isValue);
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
                    if (implementationReturn == slotReturn || BirTypeLowering.SamePhysicalSlotType(slotReturn,
                        implementationReturn,
                        new BirTypeLowering.PhysicalTypeContext(refs, isValue: isValue),
                        returnPosition: true,
                        leftReturnsValue: returnsValue,
                        compareSlotOwners: true)
                        || KotlinOverrideSlotBridge.IsErasureDivergence(slotReturn, implementationReturn,
                            suspend ? declaration.Return : refs.DeclarationSourceReturn(frameId) ?? declaration.Return)) continue;
                    TypeNode Physical(TypeNode type) => BirTypeLowering.LowerPhysicalType(type, new BirTypeLowering.PhysicalTypeContext(refs, isValue: isValue), typeArg: false);
                    if (owner.Kind == "class" && hierarchy.Value.TryGetValue(owner.Name, out var cls)
                        && KotlinOverrideSlotBridge.HasNativeBaseMapping(cls, hierarchy.Value, refs, Physical,
                            descriptorOwner, selectedMethod, explicitOnly: true)
                        && !KotlinOverrideSlotBridge.ReachesFromDeclaredPhysicalInterface(KotlinOverrideSlotBridge.DeclaredFaces(cls, owner.Carrier), descriptorOwner,
                            hierarchy.Value, refs, isValue, null)) continue;
                    var slotSignature = refs.EmittedMethodSignature(selectedMethod).Parameters
                        .Select(type => SupertypeGraph.SubstOwnerTvs(type, descriptorOwner.Args ?? [])).ToArray();
                    var key = SourceBridgeKey(implementation, arity,
                        KotlinOverrideSlotBridge.MethodTypeParameterShapeKey(declarationParameters, frameArguments),
                        slotSignature, slotReturn, valueReturn, refs, isValue);
                    if (!bridges.TryGetValue(key, out var bridge))
                    {
                        bridge = BuildSourceBridge(owner, implementation, slotSignature, slotReturn, logicalResult,
                            $"dotkt$covar${SafeName(implementation.Name.Value)}${ordinal++}", valueReturn);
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
        IReadOnlyDictionary<string, SourceDefinition> definitions, ReferenceMetadataIndex refs,
        ValueTypeOracle isValue, GenericRepresentationPolicy representations)
    {
        var frames = refs.NullableTypeFrames.ToDictionary(pair => pair.Key, pair => pair.Value);
        foreach (var declaration in definitions.Values)
            if (NullableRepresentationViews.TypeFacts((BirGraphValue)declaration.Declaration)?.NullableFrame is { } frame)
                frames[declaration.Name] = frame;
        return new NullableRepresentationTypes(NullableRepresentationViews.TypeFacts((BirGraphValue)owner.Declaration)?.NullableFrame,
            null, frames, isValue, policy: representations);
    }

    static SourceBridgedSlot SourceBridgeKey(BirFunctionDeclaration implementation, int arity, string constraints, TypeNode[] parameters,
        TypeNode result, bool valueReturn, ReferenceMetadataIndex refs, ValueTypeOracle isValue)
        => new(implementation, arity + "<" + constraints + ">(" + string.Join(",", parameters.Select(type =>
            ReferencedPhysicalTypeKey(type, refs, isValue))) + ")->" + ReferencedPhysicalTypeKey(result, refs, isValue)
            + (valueReturn ? "[value-return]" : ""));

    static BirFunctionDeclaration BuildSourceBridge(SourceDefinition owner, BirFunctionDeclaration implementation,
        TypeNode[] parameters, TypeNode result, TypeNode logicalResult, string name, bool valueReturn, TypeNode[] signature = null)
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
        var call = new BirCallInstance { OwnerType = new TypeNode.Fqn(owner.Name, ownerArguments.Length == 0 ? null : ownerArguments),
            Virtual = true, ClrOwnerResolved = true, _exactExistentialBridgeOwnerCall = true,
            Recv = new BirThis(), Method = implementation.Name,
            Sig = source.Select(FunctionSignatureIdentity.SignatureType).ToArray(),
            DeclarationId = implementation.DeclarationId,
            DynRet = BirGraphValue.CopyType(implementation.Ret.OrDefault()), Ret = BirGraphValue.CopyType(implementation.Ret.OrDefault()),
            Args = bridgeParameters.Select(parameter => (IBirExpression)new BirLocal { Name = parameter.Name }).ToArray() };
        if (SourceSuspend(implementation)) call.SuspendCall = true;
        if (implementation.TypeParams.HasValue)
            call.TypeArgs = Enumerable.Range(0, implementation.TypeParams.Value.Length).Select(index => (TypeNode)new TypeNode.Tv("method", index)).ToArray();
        var bridge = new BirFunctionDeclaration { Name = name, Static = false, Override = false, Virtual = true,
            Abstract = false, ObjectOverride = false, Vis = "private", Generated = true, Params = bridgeParameters,
            Ret = BirGraphValue.CopyType(result), Body = new IBirStatement[] { new BirReturn { Value = call } },
            Attrs = Array.Empty<BirAttribute>(), PhysicalSlotBridge = true,
            OverrideAdapterGroup = new KotlinOverrideSlotBridge.OverrideAdapterOrigin(implementation.DeclarationId.OrDefault()),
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
        if (implementation.TypeParams.HasValue)
            bridge.TypeParams = implementation.TypeParams.Value.Select(parameter => (BirTypeParameter)parameter.DeepClone()).ToArray();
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
