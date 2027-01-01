using DotKt.Bir;
using DotKt.Bir.Lowering;
using Def = SupertypeGraph.Def;

static partial class KotlinOverrideSlotBridge
{
    // OverrideViews interns the exact local declaration or selected inherited
    // header (including its application). Identical ABI shapes need not call
    // the same body. Interface forwarders must also keep distinct slot rows.
    readonly record struct ForwarderKey(OverrideMethod Body, string Shape, string Accessor,
        OverrideMethod LocalSlot, System.Reflection.MethodInfo ReferenceSlot, bool TaskOnly);

    sealed record SelectedSlot(TypeNode.Fqn SemanticSpec, TypeNode.Fqn DescriptorSpec, bool IsInterface,
        bool Referenced, bool HasDefault, string IdentityName, string DescriptorMember, string PropertyAccessor,
        TypeNode[] Parameters, TypeNode Return, OverrideMethod Implementation, BirTypeParameter[] TypeParameters,
        bool UnitValueReturn = false, TypeNode[] Signature = null,
        TypeNode SemanticReturn = null, OverrideMethod SelectedLocal = null, string SelectedReferencedDeclarationId = null,
        System.Reflection.MethodInfo NativeInterfaceMethod = null, TypeNode[] NativeBaseParameterViews = null,
        System.Reflection.MethodInfo NativeBaseMethod = null, OverrideEdge SelectedReferenceOverride = null,
        System.Reflection.MethodInfo ReferencedMethod = null,
        TypeNode[] DeclaredParameters = null, TypeNode DeclaredReturn = null,
        TypeNode.Fqn AuthoredOwner = null, TypeNode SignatureReturn = null)
    {
        internal ForwarderKey Forwarder(Func<TypeNode, string> physical, bool interfaceOwner,
            string nativeFrame = null, bool taskOnly = false)
        {
            var shape = IdentityName + "`" + Implementation.Arity + "("
                + string.Join(",", (Signature ?? Parameters).Select(physical)) + ")->" + physical(SignatureReturn ?? Return);
            if (nativeFrame != null) shape += "[native-frame:" + nativeFrame + "]";
            // Local slots can acquire distinct custom modifiers when their open
            // declarations are sealed. Do not merge different applications on
            // the basis of their pre-allocation value signature.
            bool separate = interfaceOwner || (SelectedLocal != null && Parameters.Length != 0);
            if (separate) shape += "[slot:" + SupertypeGraph.TypeKey(DescriptorSpec) + "::" + DescriptorMember + "]";
            if (UnitValueReturn) shape += "[value-return]";
            return new(Implementation, shape, PropertyAccessor, separate ? SelectedLocal : null,
                interfaceOwner ? ReferenceMethod : null, taskOnly);
        }

        internal System.Reflection.MethodInfo NativeMethod =>
            IsInterface ? NativeInterfaceMethod : NativeBaseMethod;

        internal System.Reflection.MethodInfo ReferenceMethod => NativeMethod ?? ReferencedMethod;
    }

    // The selected Kotlin declaration's own types, read from its identity before its owner's arguments close them:
    // they say which slot positions the declaration states as a literal Any and which hold one of its type
    // variables. The hot MethodDef of a suspend declaration completes its Kotlin result through the slot's
    // single-argument carrier, so that result is stated inside the carrier. A slot with no Kotlin declaration
    // (a native CLR MethodDef) has no such reading.
    static (TypeNode[] Parameters, TypeNode Return) SelectedDeclaredSignature(ReferenceMetadataIndex refs, string declarationId,
        TypeNode slotReturn)
    {
        if (declarationId == null || refs.DeclarationSourceReturn(declarationId) is not { } semanticReturn) return (null, null);
        var parameters = refs.DeclarationSourceParameters(declarationId);
        if (refs.DeclarationIsSuspend(declarationId) && slotReturn is TypeNode.Fqn { Args: [_] } carrier
            && !(semanticReturn is TypeNode.Fqn semantic && SupertypeGraph.TypeKey(semantic with { Args = null })
                == SupertypeGraph.TypeKey(carrier with { Args = null })))
            semanticReturn = carrier with { Args = [semanticReturn] };
        return (parameters, semanticReturn);
    }

    static string SelectedSlotKey(SelectedSlot slot, ReferenceMetadataIndex refs = null, Func<TypeNode,TypeNode> lower = null)
    {
        TypeNode Physical(TypeNode type) => ClrMemberResolution.SelectedPhysicalSlotKey(
            lower == null ? type : lower(type), refs);
        string Key(TypeNode type) => SupertypeGraph.TypeKey(Physical(type));
        return Key(slot.DescriptorSpec) + "::" + slot.DescriptorMember
            + "`" + slot.Implementation.Arity + "(" + string.Join(",", (slot.Signature ?? slot.Parameters).Select(Key))
            + ")->" + Key(slot.SignatureReturn ?? slot.Return)
            + MethodTypeParameterShapeKey(slot.TypeParameters, slot.SemanticSpec.Args ?? [], Physical);
    }

    static void SelectSlots(OverrideOwner owner, IReadOnlyDictionary<string, Def> defs, OverrideViews views,
        IEnumerable<OverrideMethod> candidates, TypeNode[] ownArgs, ValueTypeOracle isValue, ReferenceMetadataIndex refs,
        Phase phase, bool refBuild, IReadOnlySet<string> localTypeNames, NullableRepresentationTypes sourceMapping,
        GenericRepresentationPolicy representations, Func<TypeNode,TypeNode,bool> carrierSeam, Action<SelectedSlot> fill,
        IReadOnlyDictionary<OverrideMethod,TypeNode[]> inheritedSignatures = null,
        BirTypeLowering.PhysicalTypeContext metadataProjection = null, Func<TypeNode,TypeNode> physicalSlotType = null,
        Func<OverrideMethod, TypeNode.Fqn> inheritedOwner = null,
        Func<TypeNode, TypeNode, bool> selectedInterfaceApplication = null,
        Func<TypeNode, TypeNode, bool> selectedLocalViewApplication = null, InnerApplicationOrder sourceApplicationOrder = null)
    {
        var cls = owner.Definition;
        var inheritedSlots = new List<(SelectedSlot Slot, string Key)>();
        var ownedSlots = new HashSet<string>(StringComparer.Ordinal);
        void Select(SelectedSlot slot)
        {
            if (inheritedSignatures is { Count: > 0 })
            {
                // Compare the ABI written by this phase: an inherited view can
                // still carry a Kotlin alias where an owned slot has its CLR type.
                var key = SelectedSlotKey(slot, refs, physicalSlotType);
                if (inheritedSignatures.ContainsKey(slot.Implementation))
                {
                    inheritedSlots.Add((slot, key));
                    return;
                }
                ownedSlots.Add(key);
            }
            fill(slot);
        }
        var reached = SupertypeGraph.Reachable(cls, defs, refs).ToArray();
        bool ReachesSourceApplication(BirOverride edge) => reached.Any(target =>
            SupertypeGraph.SelectsLocalApplication(edge, target.spec, selectedLocalViewApplication));
        foreach (var (spec, supIsInterface) in reached)
        {
            // These declarations own Kotlin dispatch, not matching IDictionary MethodDefs.
            // The map capability and native-facade passes own the two independent obligations.
            if (!refBuild && refs?.CollectionProtocols.IsMapContractOwner(spec) == true) continue;
            // A semantic interface edge can project to a CLR class. It cannot
            // contribute an interface MethodImpl; actual interface ancestors
            // and the independently reached base-class slots are still visited.
            if (phase == Phase.PhysicalBridges && !refBuild && supIsInterface
                && refs?.ResolveNetType(physicalSlotType?.Invoke(spec) as TypeNode.Fqn ?? spec) is { IsInterface: false })
                continue;
            if (spec.DeclarationAssembly != null || !defs.TryGetValue(spec.Name, out var sup))
            {
                // A referenced BASE CLASS reaches the same arm; only its wiring differs (a MethodImpl against the
                // constructed base rather than the interface), and the emitter resolves that base externally.
                SelectReferenceSlots(owner, defs, spec, supIsInterface, candidates, ownArgs, isValue, refs, phase, sourceMapping, representations,
                    Select, suspendValues: phase == Phase.SuspendValueBridges, nativeAliases: !refBuild, metadataProjection: metadataProjection,
                    physicalSlotType: physicalSlotType, selectedInterfaceApplication: selectedInterfaceApplication, refBuild: refBuild);
                continue;
            }
            var supArgs = SupertypeGraph.EffectiveArgs(spec, sup.Arity);
            if (supArgs == null) continue;

            var superOwner = views.Owner(sup);
            foreach (var slot in superOwner.Methods.ToList())
            {
                // Physical MethodImpl bodies are not Kotlin declarations and therefore cannot introduce another
                // source override slot in a derived type. Re-consuming one here can make a derived interface target
                // the private/final bridge of its base interface, which is not a valid declaration MethodDef.
                if (slot.Static || slot.PhysicalBridge
                    || slot.Name is not string name
                    || !slot.ParamsPresent) continue;
                var methodArity = slot.Arity;
                var slotParamNodes = slot.Parameters;
                // `Subst(Erase(declared), typeArgs)` and never `Erase(Subst(...))` — a substituted `Nullable(kotlin.Int)`
                // has no type variable left to erase and would state the wrong slot. The erasure is idempotent, so
                // this reads the same slot before the sweep has run and after. Once physical bridges run,
                // generated signatures already own their CLR ABI: in particular Task<Nullable<V>> was introduced
                // by suspend lowering, not by a Kotlin generic instantiation, and must not be erased again.
                var rawSlotParams = slotParamNodes
                    .Select(p => p.Type).ToArray();
                var slotParams = rawSlotParams
                    .Select(t => t == null ? null : SupertypeGraph.SubstOwnerTvs(
                        DeclaredSlot(t, isValue, physical: phase == Phase.PhysicalBridges), supArgs)).ToArray();
                // A base declaration can keep its Kotlin return T but complete Task<object>
                // to implement an ancestor. Build the adapter before the Task body is emitted.
                var slotRet0 = phase == Phase.SuspendValueBridges
                    && !IsVoid(slot.Return) && !IsUnitValueSlot(slot.Return)
                    ? slot.Source?.SuspendTaskResult.OrDefault() ?? slot.Return : slot.Return;
                if (slotParams.Any(p => p == null) || slotRet0 == null) continue;
                var slotRet = SupertypeGraph.SubstOwnerTvs(
                    DeclaredSlot(slotRet0, isValue, physical: phase == Phase.PhysicalBridges), supArgs);
                var slotReturnsValue = !IsVoid(slotRet0) || slot.ReturnsValue;

                slot.Property(out var propertyName, out var accessorKind);
                var semanticName = propertyName ?? slot.KotlinSourceMember
                    ?? slot.ExistentialSourceMember ?? name;
                var selectionParams = slotParamNodes.Select((parameter, index) =>
                    parameter.SelectionSignature is TypeNode signature
                        ? SupertypeGraph.SubstOwnerTvs(signature, supArgs)
                        : slotParams[index]).ToArray();
                // A prior pass may already have materialized a final inherited method's forwarding declaration.
                // Its selected override owns this slot; the inherited fact must not make that declaration ambiguous.
                var implementer = FindImplementer(owner, owner.Methods,
                    slot.DeclarationId, propertyName, accessorKind,
                    methodArity, selectionParams, slot.TypeParameters, supArgs, ownArgs,
                    semanticSlotTypeParams: SourceParameters(slot), carrierSeam: carrierSeam, slotSource: slot.Source,
                    slotApplication: spec, selectedApplication: selectedLocalViewApplication,
                    reachesSourceApplication: ReachesSourceApplication, sourceApplicationOrder: sourceApplicationOrder)
                    ?? FindImplementer(owner, candidates.Where(candidate => inheritedSignatures?.ContainsKey(candidate) == true),
                        slot.DeclarationId, propertyName, accessorKind,
                        methodArity, selectionParams, slot.TypeParameters, supArgs, ownArgs,
                        inheritedSignatures, SourceParameters(slot), carrierSeam, slot.Source, spec, selectedLocalViewApplication,
                        ReachesSourceApplication, sourceApplicationOrder);
                if (implementer is not { } selected) continue;
                var impl = selected.Method;
                // A locally-emitted Kotlin interface may itself be @ClrTypeAlias-bound to a referenced CLR
                // interface. Its Kotlin accessor keeps the dedicated property name, while the MethodImpl descriptor
                // must name the exact external Property/MethodSemantics accessor (Collection.size -> get_Count).
                // Resolve that allocation from metadata here; never infer it from either accessor spelling.
                // The introducing declaration's explicit name can identify this physical slot before
                // final allocation. The descriptor still carries the selected declaration identity so any
                // name inherited through an intermediate override can be applied by the allocator.
                // Suspend cold entries already carry their final role-suffixed name and no explicitClrName field.
                var explicitDescriptorMember = slot.ExplicitClrName;
                var descriptorMember = explicitDescriptorMember ?? name;
                var descriptorOwner = spec;
                var loweredDescriptorOwner = refBuild || refs == null ? null : BirTypeLowering.LowerPhysicalType(spec,
                    new BirTypeLowering.PhysicalTypeContext(refs, isValue: isValue, localTypes: localTypeNames),
                    typeArg: false) as TypeNode.Fqn;
                System.Reflection.MethodInfo selectedNativeMethod = null;
                // The stdlib reference twin publishes the Kotlin declarations.
                // Only the runtime twin implements the local alias's CLR face.
                if (propertyName == null && !refBuild && refs != null && loweredDescriptorOwner != null
                    && loweredDescriptorOwner.Name != spec.Name
                    && refs.ResolveNetType(loweredDescriptorOwner) is { IsInterface: true } nativeOwner
                    && (MemberCallSubstitution.ReadLocalIntrinsic(slot.Source)
                        ?? ResolveSlotName(slot, refs)) is { } aliasedPhysicalMember)
                {
                    var comparableParams = slotParams.Select(parameter => BirTypeLowering.LowerPhysicalType(parameter,
                        new BirTypeLowering.PhysicalTypeContext(refs, isValue: isValue, localTypes: localTypeNames),
                        typeArg: false)).ToArray();
                    selectedNativeMethod = ClrMemberResolution.ResolveAliasedInterfaceMethodByShape(
                            null, refs, loweredDescriptorOwner, aliasedPhysicalMember, methodArity, comparableParams,
                            MethodTypeParameterShapeKey(slot.TypeParameters, supArgs, refs.WitnessConstraintKey),
                            out var declarationOwner, out var declarationMember,
                            out var physicalParams, out var physicalRet);
                    if (selectedNativeMethod == null)
                        throw new InvalidOperationException(
                            $"bir2cir: aliased interface slot '{spec.Name}.{semanticName}`{methodArity}' "
                            + $"does not resolve to '{loweredDescriptorOwner.Name}.{aliasedPhysicalMember}'");
                    // Reflection reports the actual declaring interface. A derived semantic alias may repeat a
                    // source declaration while its CLR face only inherits the base slot; that base semantic edge is
                    // visited separately and owns the one valid MethodImpl.
                    if (selectedNativeMethod.DeclaringType != nativeOwner) continue;
                    descriptorOwner = declarationOwner;
                    descriptorMember = declarationMember;
                    slotParams = physicalParams;
                    slotRet = physicalRet;
                    slotReturnsValue = !SignatureValueTypes.IsVoid(physicalRet);
                }
                if (propertyName != null && !refBuild && refs != null
                    && superOwner.Source.Attrs.OrDefault()?.Any(attribute => attribute.Attr.OrDefault()
                        is TypeNode.Fqn { Name: "kotlin.clr.ClrTypeAlias" or "kotlin.clr.ClrIntrinsic" }) == true)
                {
                    // Standard-library alias bodies consume their own reference
                    // twin's declaration binding. A nominal local slot must
                    // never ask the reference index to find its accessor.
                    if (loweredDescriptorOwner == null
                        || !refs.TrySelectedNullableDeclaration(spec, slot.DeclarationId, accessorKind,
                            false, slotParams.Length, methodArity, out var selectedAccessor)
                        || refs.SelectAliasedPropertyOverride(spec, loweredDescriptorOwner, selectedAccessor,
                            out descriptorOwner, out _) is not { } nativeAccessor) continue;
                    selectedNativeMethod = nativeAccessor;
                    descriptorMember = selectedNativeMethod.Name;
                }
                // A generated existential slot carries its source-property association only as metadata; its
                // compiler-assigned `$star$...` name is already the physical declaration and bypasses this ordinary
                // source-property allocation.
                else if (propertyName != null && name == propertyName && explicitDescriptorMember == null
                    && !slot.PropertyCarrierPresent)
                {
                    // Only a not-yet-allocated declaration needs its default.
                    // An existing physical name may come from a selected base or interface slot.
                    descriptorMember = slot.Source?.SelectedClrAccessorName ?? KotlinPropertyAccessors.PhysicalName(propertyName, accessorKind);
                }
                var slotHasDefault = supIsInterface && !slot.Abstract
                    && slot.BodyPresent;
                Select(new SelectedSlot(spec, descriptorOwner, supIsInterface, false, slotHasDefault,
                    semanticName, descriptorMember, accessorKind,
                    slotParams, slotRet, impl, slot.TypeParameters,
                    slotReturnsValue && IsUnitValueSlot(slotRet),
                    descriptorOwner.Name == spec.Name
                        ? slotParamNodes.Select((parameter, index) =>
                            parameter.Signature is TypeNode discriminator
                                ? (TypeNode)new TypeNode.Mod(false,
                                    SupertypeGraph.SubstOwnerTvs(
                                        FunctionSignatureIdentity.DeclarationType(discriminator), supArgs), slotParams[index])
                                : slotParams[index]).ToArray()
                        : null,
                    SelectedLocal: descriptorOwner.Name == spec.Name ? slot : null,
                    NativeInterfaceMethod: selectedNativeMethod, AuthoredOwner: selected.AuthoredOwner));
            }
        }
        // Resolve owned claims across the complete supertype closure before admitting inherited
        // bodies. Different semantic paths may state the same physical CLR declaration.
        foreach (var claims in inheritedSlots.GroupBy(entry => entry.Key, StringComparer.Ordinal))
        {
            if (ownedSlots.Contains(claims.Key)) continue;
            var inheritedBodies = claims.DistinctBy(entry => entry.Slot.Implementation).ToArray();
            foreach (var (slot, _) in inheritedBodies)
            {
                // A class reintroducing a face inherits its nearest class
                // implementation of each exact slot. Do not let a base of
                // that class claim the same TypeSpec again.
                if (inheritedOwner?.Invoke(slot.Implementation) is { } current
                    && inheritedBodies.Any(other => other.Slot.Implementation != slot.Implementation
                        && inheritedOwner(other.Slot.Implementation) is { } nearer
                        && SupertypeGraph.ReachesClassDeclaration(nearer, current, defs, refs)
                        && !SupertypeGraph.ReachesClassDeclaration(current, nearer, defs, refs))) continue;
                fill(slot);
            }
        }
    }

    static void SelectReferenceSlots(OverrideOwner implementingTypeView, IReadOnlyDictionary<string, Def> defs, TypeNode.Fqn spec,
        bool supIsInterface, IEnumerable<OverrideMethod> methods, TypeNode[] ownArgs, ValueTypeOracle isValue,
        ReferenceMetadataIndex refs, Phase phase, NullableRepresentationTypes sourceMapping, GenericRepresentationPolicy representations,
        Action<SelectedSlot> fill, bool suspendValues = false, bool nativeAliases = false,
        BirTypeLowering.PhysicalTypeContext metadataProjection = null, Func<TypeNode, TypeNode> physicalSlotType = null,
        Func<TypeNode, TypeNode, bool> selectedInterfaceApplication = null, bool refBuild = false)
    {
        var cls = implementingTypeView.Definition;
        if (refs == null) return;
        var supArgs = spec.Args ?? Array.Empty<TypeNode>();
        TypeNode ApplicationKey(TypeNode type) =>
            ClrMemberResolution.SelectedPhysicalSlotKey(physicalSlotType?.Invoke(type) ?? BirTypeLowering.LowerPhysicalType(
                type, new BirTypeLowering.PhysicalTypeContext(refs, isValue: isValue), typeArg: false), refs);
        bool SameSourceVocabulary(TypeNode.Fqn left, TypeNode.Fqn right) =>
            left.KotlinAssembly != null && refs.IsSelectedStdlibVocabulary(right, left)
            || right.KotlinAssembly != null && refs.IsSelectedStdlibVocabulary(left, right);
        bool SameSlotDeclaration(TypeNode.Fqn left, TypeNode.Fqn right) =>
            left.DeclarationAssembly != null || right.DeclarationAssembly != null
                ? refs.SameNominalTypeDefinition(left, right) || SameSourceVocabulary(left, right)
                : SupertypeGraph.SameDeclaration(left, right, refs);
        TypeNode.Fqn[] reachedApplications = null;
        TypeNode.Fqn DescriptorApplication(TypeNode.Fqn marker, bool sameNativeDeclaration)
        {
            if (phase == Phase.PhysicalBridges)
            {
                if (sameNativeDeclaration || SameSlotDeclaration(spec, marker)) return spec;
                reachedApplications ??= SupertypeGraph.Reachable(new Def { Interfaces = [spec] }, defs, refs)
                    .Select(edge => edge.spec).ToArray();
                var candidates = reachedApplications.Where(candidate => SameSlotDeclaration(candidate, marker)).Take(2).ToArray();
                if (candidates.Length == 1) return candidates[0];
            }
            return (TypeNode.Fqn)sourceMapping.Slot(marker);
        }
        foreach (var impl in methods.ToList())
        {
            if (suspendValues && !impl.Suspend) continue;
            if (impl.Static || impl.Name is not string ownName) continue;
            if (impl.Visibility is not (null or "public" or "protected")) continue;
            if (!impl.ParamsPresent) continue;
            var ps = impl.Parameters;
            var methodArity = impl.Arity;
            IEnumerable<(OverrideEdge Edge, BirInheritedOverrideTarget Target, ExactClrMemberBinding Binding)> OverrideCandidates()
            {
                foreach (var edge in impl.Overrides)
                {
                    if (!nativeAliases || !supIsInterface || edge.Kind is not ("method" or "getter" or "setter")
                        || edge.Owner is not TypeNode.Fqn alias || alias.KotlinAssembly == null && !refs.IsAliasedOwner(alias)
                        || edge.Row?.NativeMethodKey.HasValue == true || edge.PhysicalDeclarationId != null || edge.DeclarationId != null
                        || !refs.TryResolveClrOwner(alias, out _, out var kind) || kind != "interface")
                    {
                        yield return (edge, null, null);
                        continue;
                    }
                    // An inherited Kotlin view on an aliased interface has no MethodDef. Each declaration
                    // selected THROUGH that view can bind on its own reached face.
                    if (ApplicationKey(sourceMapping.Slot(alias)) != ApplicationKey(spec)) continue;
                    foreach (var target in edge.Row?.InheritedTargets.OrDefault() ?? [])
                        if (!target.Indirect.OrDefault() && target.DeclarationId.OrDefault() is { } targetId
                            && target.Owner.OrDefault() is TypeNode.Fqn declarer
                            && refs.TryDeclarationClrBinding(targetId, declarer, out var binding)
                            && (binding.Intrinsic != null || edge.Kind != "method" && binding.PropertyName != null))
                            yield return (edge, target, binding);
                }
            }
            HashSet<(System.Reflection.Module Module, int Token, TypeNode Application)> appliedAliasSlots = null;
            foreach (var (o, inheritedAliasTarget, inheritedAliasBinding) in OverrideCandidates())
            {
                if (nativeAliases && refs.CollectionProtocols.Select(inheritedAliasTarget?.Owner.OrDefault() ?? o.Owner,
                        inheritedAliasTarget?.DeclarationId.OrDefault() ?? o.DeclarationId) is { Role: var protocol }
                    && KotlinCollectionSlotSynthesis.IsMapRole(protocol)) continue;
                // THE MARKER SAYS WHAT WAS OVERRIDDEN; THE SPEC SAYS WHERE THE SLOT IS REACHED. Those differ the
                // moment a referenced supertype inherits the member — `class C : Derived<Int>` where `accept` is
                // declared on `Sink` — so requiring the marker's owner to EQUAL the spec skipped the slot entirely.
                // The question is asked of the SPEC instead, and the reader walks the referenced supertype graph
                // itself, mapping the declaration through each supertype's arguments into the spec's own frame.
                //
                // But the two must still be RELATED, or a marker for one supertype answers against an unrelated one
                // that merely exposes the same erased shape — `class C : A<Int>, B<Int>` with `accept(T?)` on each
                // wires both slots to whichever body the first marker named. "Not declared here" establishes only
                // externality; reachability from the spec is what makes this marker THIS spec's business.
                if (o.Owner is not TypeNode.Fqn owner || owner.DeclarationAssembly == null && defs.ContainsKey(owner.Name)) continue;
                // This alias has no CLR declaration slots on Object. Its explicit value-member adapters own the
                // nominal MethodImpls, including inherited source properties with flattened override markers.
                if (nativeAliases && refs.UsesObjectValueSlots(owner)) continue;
                if (o.Member is not string member) continue;
                // A PROPERTY marker names the Kotlin property and getter/setter role. Reference metadata supplies the
                // exact physical CLR slot independently of the implementation MethodDef name.
                var overrideKind = o.Kind;
                var accessorKind = overrideKind switch { "getter" => "get", "setter" => "set", _ => null };
                var nativeKey = o.Row?.NativeMethodKey.OrDefault();
                // The cold entry of a suspend override implements the cold MethodDef of the selected declaration.
                var coldEntry = impl.SuspendSourceParametersPresent && impl.Source?.SuspendBridge.OrDefault() == false;
                // Source-owned stdlib vocabulary does not include a scope.
                // If its definition is not local, use the configured compile
                // stdlib's TypeDef when reading the exact published lineage ID.
                var inheritedViewOwner = owner.DeclarationAssembly == null && o.Row?.InheritedTargets.OrDefault() is { Length: > 0 }
                    && refs.TrySelectStdlibType(owner) is { } stdlib
                    ? owner with { KotlinAssembly = stdlib.KotlinAssembly } : owner;
                var inheritedProjectionId = inheritedAliasTarget == null
                    ? refs.PublishedInheritedProjection(inheritedViewOwner, o.Row, cold: coldEntry)
                    : null;
                if (inheritedProjectionId != null)
                {
                    // Some inherited views own a physical MethodDef without
                    // declaring a new Kotlin member. Its producer records the
                    // ID for the selected lineage on precisely this TypeDef.
                    var app = sourceMapping.Slot(owner);
                    if (ApplicationKey(app) != ApplicationKey(spec)
                        && selectedInterfaceApplication?.Invoke(AuthoredOverrideOwner(o), spec) != true) continue;
                    owner = inheritedViewOwner;
                }
                // A view only contributes a MethodImpl if it publishes a MethodDef of its own. Its reached
                // declarations already participate through their own edges and constructed owner applications in
                // the flattened closure. Binding those MethodDefs a second time on the view changes the slot.
                if (nativeKey == null && o.PhysicalDeclarationId == null && o.DeclarationId == null
                    && inheritedAliasTarget == null && inheritedProjectionId == null
                    && !DeclarationIdentityBinding.SelectsMethodDefinition(o.Row))
                    continue;
                var markerDefinition = nativeKey == null && accessorKind == null ? null
                    : refs.OverrideMethodOwner(owner, o.PhysicalDeclarationId ?? o.DeclarationId, nativeKey);
                var keyedDeclaration = nativeKey != null && owner.DeclarationAssembly != null && markerDefinition != null;
                if (keyedDeclaration && supIsInterface
                    && phase is Phase.DeclarationMoves or Phase.PhysicalBridges)
                {
                    // A MethodDef key is open: I<string>.M and I<object>.M use the same key,
                    // but only the selected application can authorize its interface slot.
                    var selectedApplication = sourceMapping.Slot(owner);
                    if (ApplicationKey(selectedApplication) != ApplicationKey(spec)
                        && selectedInterfaceApplication?.Invoke(AuthoredOverrideOwner(o), spec) != true) continue;
                }
                // Resolve the declaration before two distinct Kotlin applications can become
                // the same carrier. A fake override on an intermediate type is not a MethodDef.
                if (phase == Phase.DeclarationMoves && !supIsInterface && o.Row != null
                    && !o.Row.ProjectedNativeBase.Selected && (accessorKind != null || FBoundStarProjectionErasure.ContainsExistentialProjection(owner))
                    && refs.ResolveNetType(owner) is { IsInterface: false } open)
                    o.Row.ProjectedNativeBase = (true, accessorKind == null
                        ? refs.SelectProjectedNativeBase(open, o.Row.NativeMethodKey.OrDefault())
                        : owner.Assembly != null
                            ? refs.SelectedNativePropertyOverride(open, accessorKind, o.Row.NativeMethodKey.OrDefault(), out _)
                            : SelectedAliasedNativeProperty(open, owner, o, accessorKind, ps.Length, methodArity, refs));
                var nativeSelection = o.Row?.ProjectedNativeBase ?? default;
                if (nativeSelection.Selected && (supIsInterface || nativeSelection.Method == null
                    || refs.ResolveNetType(spec) != nativeSelection.Method.DeclaringType)) continue;
                // dll2klib preserves every flattened property override owner even when the emitted CLR interface
                // hierarchy cannot preserve the semantic @ClrTypeAlias edge (Collection -> IReadOnlyCollection).
                // That exact frontend-selected owner is sufficient for a property slot. Ordinary methods need
                // declaration reachability or the exact trusted alias-to-TypeDef binding below; shape alone cannot
                // let an unrelated interface capture a marker while walking another referenced spec.
                // The graph already contains physical companion arguments; the override marker retains
                // source arity. Compare declarations in the recorded frame, not by mismatched arities.
                var selectedSlotSpec = spec;
                var sameNativeDeclaration = false;
                var markerApplication = (TypeNode.Fqn)sourceMapping.Slot(owner);
                if (markerApplication.DeclarationAssembly == null
                    && refs.SelectedReferenceMemberOwner(o.PhysicalDeclarationId ?? o.DeclarationId) is { } selectedDeclarer)
                    markerApplication = selectedDeclarer with { Args = markerApplication.Args };
                if (accessorKind == null && !SameSourceVocabulary(spec, markerApplication)
                    && !SupertypeGraph.ReachesDeclaration(spec, markerApplication, defs, refs))
                {
                    // A referenced interface records its physical native parents, while the frontend's override
                    // still names the exact Kotlin alias declaration. That explicit representation binding proves
                    // this native obligation only when both resolve to the same CLR TypeDef. Read the selected
                    // declaration in its own argument frame; do not turn aliases into general source identities.
                    if (!nativeAliases || !supIsInterface || refs.DeclaredClrAlias(markerApplication) == null
                        || refs.ResolveForeignProjectionType(markerApplication) is not { IsInterface: true } target
                        || refs.ResolveForeignProjectionType(spec) != target)
                        continue;
                    selectedSlotSpec = markerApplication;
                    sameNativeDeclaration = true;
                }
                var selectedSlotArgs = selectedSlotSpec.Args ?? Array.Empty<TypeNode>();
                var inheritedDeclarer = inheritedAliasTarget?.Owner.OrDefault() as TypeNode.Fqn;
                var sourceSlotOwner = inheritedDeclarer ?? (inheritedProjectionId != null ? owner : selectedSlotSpec);
                var sourceSlotArgs = sourceSlotOwner.Args ?? Array.Empty<TypeNode>();
                var selectedSourceId = inheritedProjectionId ?? inheritedAliasTarget?.DeclarationId.OrDefault()
                    ?? o.PhysicalDeclarationId ?? o.DeclarationId;
                System.Reflection.MethodInfo nativeInterfaceSlot = null;
                System.Reflection.MethodInfo nativeKeySlot = null;
                if (accessorKind == null && nativeKey != null)
                {
                    if (markerDefinition != null && markerDefinition.IsInterface == supIsInterface)
                    {
                        // Read the selected declaration even when the early pass only needs its semantic bounds.
                        nativeKeySlot = nativeSelection.Method ?? ClrDeclarationMatching.OverrideForNativeKey(
                            refs, markerDefinition, nativeKey, declaredOnly: keyedDeclaration);
                        if (refs.DefinitionOf(spec) != nativeKeySlot.DeclaringType) continue;
                        if (supIsInterface) nativeInterfaceSlot = nativeKeySlot;
                    }
                    else if (keyedDeclaration) continue;
                }
                // For a native class the authored override and the single reached
                // base can close the same MethodDef at different representations.
                // Select the overload in the former frame, emit its slot in the latter.
                var lookupArgs = phase == Phase.PhysicalBridges && !supIsInterface && (accessorKind == null || nativeSelection.Method != null)
                    && !refs.HasDotKtOwner(spec) && SameSlotDeclaration(spec, owner)
                    ? owner.Args ?? Array.Empty<TypeNode>() : selectedSlotArgs;
                // A referenced interface can redeclare a Kotlin property while its flattened override facts also name
                // an inherited semantic declaration whose CLR slot has a different identity. Resolve each property
                // marker against the declaration OWNER it names, not only against the directly-listed interface spec:
                // one implementing accessor may owe MethodImpls to both the redeclared Kotlin accessor and (for
                // example) Collection.size's IReadOnlyCollection<T>.get_Count slot.
                var selectedSpec = accessorKind != null ? owner : spec;
                var selectedArgs = selectedSpec.Args ?? Array.Empty<TypeNode>();
                var physicalSelectedSpec = accessorKind != null && inheritedDeclarer == null
                    ? (TypeNode.Fqn)sourceMapping.Slot(selectedSpec) : selectedSpec;
                var nativeOwner = accessorKind == null ? null : markerDefinition;
                var scopedNativeProperty = accessorKind != null && (keyedDeclaration || selectedSpec.Assembly != null);
                // The closure also contains fake overrides. They do not own
                // MethodDefs and cannot authorize a second metadata selection.
                if (scopedNativeProperty && o.Row?.NativeMethodKey.OrDefault() == null) continue;
                if (nativeOwner != null)
                {
                    // Wait for the actual erased graph, then close this declaration through its reached
                    // application. A native ancestor can fix Nullable<V> independently of Kotlin's arguments.
                    if (phase != Phase.PhysicalBridges
                        || refs.DefinitionOf(spec) != nativeOwner) continue;
                    physicalSelectedSpec = spec;
                }
                // A class has one base chain. Bind its property only at the reached
                // declarer: the edge already carries the exact CLR storage arguments.
                else if (phase == Phase.PhysicalBridges && accessorKind != null
                    && refs.HasDotKtOwner(selectedSpec) && !refs.IsInterfaceType(physicalSelectedSpec))
                {
                    if (supIsInterface || !SameSlotDeclaration(spec, physicalSelectedSpec)) continue;
                    physicalSelectedSpec = spec;
                }
                // Kotlin-owned applications close V? as object, while the implementing scalar getter keeps
                // Nullable<V>. Close the owner and slot together in that same argument frame.
                else if (accessorKind != null && representations?.OwnsValueSlots(selectedSpec) == true)
                    physicalSelectedSpec = (TypeNode.Fqn)NullableGenericErasure.EraseArgument(physicalSelectedSpec, isValue);
                var physicalSelectedArgs = physicalSelectedSpec.Args ?? Array.Empty<TypeNode>();
                string selectedPhysicalMember = null;
                var accessorDeclarer = inheritedDeclarer ?? selectedSpec;
                var selectedAccessorId = accessorKind != null ? selectedSourceId : null;
                MemberBinding selectedAccessor = null;
                if (selectedAccessorId != null && selectedSpec.Assembly == null
                    && !refs.TrySelectedNullableDeclaration(accessorDeclarer, selectedAccessorId, accessorKind,
                        isStatic: false, ps.Length, methodArity, out selectedAccessor)) continue;
                var aliasedAccessor = accessorKind != null && refs.IsAliasedOwner(selectedSpec);
                BirTypeParameter[] selectedSlotTypeParams = null;
                var slotReturnsValue = false;
                TypeNode slotRet0;
                TypeNode[] slotParams0;
                TypeNode[] signatureParameters = null;
                bool[] refused;
                var physicalProjection = !suspendValues && accessorKind == null
                    && impl.SuspendSourceParametersPresent ? ownName : null;
                System.Reflection.MethodInfo projectedMethod = null;
                if (phase == Phase.PhysicalBridges
                    && (inheritedProjectionId != null ? refs.ReadPublishedMethodDefinition(owner, inheritedProjectionId)
                        : physicalProjection != null
                            ? refs.SelectedReferenceMethod(o.PhysicalDeclarationId ?? o.DeclarationId) : null) is { } selectedProjection)
                {
                    if (selectedProjection.DeclaringType.IsInterface != supIsInterface
                        || refs.DefinitionOf(spec) != selectedProjection.DeclaringType) continue;
                    projectedMethod = selectedProjection;
                    if (supIsInterface) nativeInterfaceSlot = projectedMethod;
                }
                // Reachable enumerates the declaration's ancestors independently. A
                // class can expose an abstract interface member without declaring a
                // class MethodDef for it. An inherited lookup must not manufacture
                // a class MethodImpl against that absent declaration.
                var semanticSelection = phase == Phase.DeclarationMoves;
                // A generic Kotlin interface method is declared by the TypeDef in its
                // identity metadata. A derived interface can expose the method without
                // declaring it, even when it declares a different overload with that name.
                // Reachable visits the actual declaring interface in its own argument frame.
                var declarationId = o.PhysicalDeclarationId ?? o.DeclarationId;
                if (supIsInterface && methodArity > 0 && accessorKind == null
                    && refs.TryDeclarationSignatureSlot(declarationId, out var identified) && identified.IsInterface)
                {
                    var selectedOwner = refs.DeclarationOwner(declarationId)
                        ?? throw new InvalidOperationException("The selected interface slot has no declaring TypeDef");
                    if (!SameSlotDeclaration(spec, selectedOwner)) continue;
                }
                var nativeBaseMethod = nativeSelection.Method ?? (supIsInterface ? null : projectedMethod ?? nativeKeySlot);
                ReferencedMethodDeclaration selectedClassDeclaration = null;
                System.Reflection.MethodInfo referencedMethod = null;
                var hasSelectedBody = false;
                if (!supIsInterface && accessorKind == null && physicalProjection == null && nativeKeySlot == null
                    && refs.HasDotKtOwner(spec)
                    && ((inheritedProjectionId ?? o.DeclarationId) is not { } selectedClassId
                    || !refs.TrySelectedOverrideDeclaration(spec, member, null,
                        semanticSelection
                            ? impl.Frame?.SourceArity ?? methodArity
                            : methodArity,
                        supArgs,
                        MethodTypeParameterShapeKey(semanticSelection ? AuthoredParameters(impl) : impl.TypeParameters, ownArgs,
                            semanticSelection ? null : refs.PhysicalConstraintType),
                        selectedSuspend: suspendValues || semanticSelection && impl.Suspend, out selectedClassDeclaration,
                        semanticConstraints: semanticSelection,
                        selectedDeclarationId: selectedClassId, physicalValueSignature: phase == Phase.PhysicalBridges)))
                    continue;
                var selectedNative = projectedMethod ?? nativeKeySlot ?? nativeSelection.Method;
                if (phase == Phase.PhysicalBridges && scopedNativeProperty)
                {
                    selectedNative ??= refs.SelectedNativePropertyOverride(nativeOwner, accessorKind,
                        o.Row.NativeMethodKey.Value, out _);
                    if (selectedNative == null) continue;
                }
                if (phase == Phase.PhysicalBridges && selectedNative != null)
                {
                    if (selectedNative.DeclaringType.IsInterface) nativeInterfaceSlot = selectedNative;
                    else nativeBaseMethod = selectedNative;
                    var nativeSignature = refs.EmittedMethodSignature(selectedNative);
                    signatureParameters = nativeSignature.Parameters;
                    slotParams0 = signatureParameters.Select(SignatureValueTypes.Of).ToArray();
                    slotRet0 = SignatureValueTypes.Of(nativeSignature.Return);
                    selectedSlotTypeParams = selectedNative.GetGenericArguments().Select(refs.SelectedNativeTypeParameter).ToArray();
                    selectedPhysicalMember = selectedNative.Name;
                    slotReturnsValue = !IsVoid(slotRet0);
                    refused = null;
                }
                else if (suspendValues)
                {
                    var suspendDeclaration = selectedClassDeclaration;
                    if (accessorKind != null || suspendDeclaration == null && (selectedSourceId == null || !refs.TrySelectedOverrideDeclaration(
                        inheritedAliasTarget == null ? spec : sourceSlotOwner, member, null, methodArity,
                        inheritedAliasTarget == null ? supArgs : sourceSlotArgs,
                        MethodTypeParameterShapeKey(impl.TypeParameters, ownArgs, refs.PhysicalConstraintType), selectedSuspend: true,
                        out suspendDeclaration, semanticConstraints: false, selectedDeclarationId: selectedSourceId)))
                        continue;
                    if (!suspendDeclaration.IsOverridable) continue;
                    hasSelectedBody = suspendDeclaration.HasPublicInstanceBody;
                    referencedMethod = suspendDeclaration.MethodDefinition;
                    // The hot MethodDef states the completion type. Retain the logical result
                    // when it already has that representation (notably nullable Unit).
                    slotRet0 = suspendDeclaration.Return;
                    if (SuspendColdLowering.ReturnsSuspendTask(refs, suspendDeclaration)
                        && refs.LinkMethodSignature(refs.EmittedMethodOf(suspendDeclaration.MethodDefinition), required: true).Return
                            is TypeNode.Fqn { Args: [var completion] }
                        && !BirTypeLowering.SamePhysicalSlotType(slotRet0,
                            completion,
                            new BirTypeLowering.PhysicalTypeContext(refs, refBuild: refBuild, isValue: isValue),
                            returnPosition: false))
                        slotRet0 = completion;
                    slotParams0 = suspendDeclaration.PhysicalParameters;
                    signatureParameters = suspendDeclaration.SignatureParameters;
                    refused = null;
                    selectedPhysicalMember = suspendDeclaration.PhysicalMember;
                    selectedSlotTypeParams = suspendDeclaration.TypeParams;
                    slotReturnsValue = !IsVoid(slotRet0);
                }
                else if (phase == Phase.PhysicalBridges && (accessorKind != null || selectedClassDeclaration != null))
                {
                    // A late MethodImpl names the referenced MethodDef, not its
                    // Kotlin metadata view (e.g. a constructed result stored as a carrier).
                    // An aliased accessor takes its slot from the explicit CLR mapping below,
                    // not from a shipped twin of its source declaration.
                    var declaration = selectedClassDeclaration;
                    if (declaration == null && !refs.TrySelectedOverrideDeclaration(accessorDeclarer, member, accessorKind,
                            methodArity, accessorDeclarer.Args ?? [],
                            MethodTypeParameterShapeKey(impl.TypeParameters, ownArgs, refs.PhysicalConstraintType), selectedSuspend: false,
                            out declaration,
                            semanticConstraints: false, selectedDeclarationId: selectedAccessorId ?? throw new InvalidOperationException(
                                $"bir2cir: accessor override '{accessorDeclarer.Name}.{member}' reached slot selection without its selected declaration"),
                            physicalValueSignature: !aliasedAccessor)) continue;
                    if (!declaration.IsOverridable) continue;
                    hasSelectedBody = declaration.HasPublicInstanceBody;
                    referencedMethod = declaration.PhysicalDeclaration;
                    slotRet0 = declaration.PhysicalReturn;
                    slotParams0 = declaration.PhysicalParameters;
                    selectedPhysicalMember = declaration.PhysicalMember;
                    signatureParameters = declaration.SignatureParameters;
                    selectedSlotTypeParams = declaration.TypeParams is { Length: > 0 } ? declaration.TypeParams : null;
                    slotReturnsValue = declaration.ReturnsValue;
                    refused = null;
                }
                else
                {
                    MemberBinding discovered = null;
                    var foundSlot = accessorKind != null
                        ? refs.NullableSlotsOfSelectedDeclaration(selectedAccessor ?? throw new InvalidOperationException(
                                $"bir2cir: accessor override '{selectedSpec.Name}.{member}' reached slot selection without its selected declaration"),
                            property: true, includeClosedPropertyReturn: true, out slotRet0, out slotParams0, out refused)
                        : refs.TrySelectedNullableGenericSlot(sourceSlotOwner, isStatic: false, ps.Length, methodArity,
                            inheritedAliasTarget == null ? lookupArgs : sourceSlotArgs,
                            nativeKeySlot != null ? null : MethodTypeParameterShapeKey(
                                phase == Phase.DeclarationMoves ? AuthoredParameters(impl) : impl.TypeParameters, ownArgs,
                                phase == Phase.DeclarationMoves ? null : refs.PhysicalConstraintType),
                            out slotRet0, out slotParams0, out refused,
                            out selectedPhysicalMember, out selectedSlotTypeParams, out slotReturnsValue,
                            out discovered,
                            phase == Phase.DeclarationMoves,
                            // Suspend lowering supplied the physical MethodDef and preserved the unchanged source
                            // override marker; its cold/Task projection reads the selected declaration's physical signature.
                            physicalProjection, selectedSourceId, selectedNativeSlot: nativeKeySlot);
                    if (!foundSlot) continue;
                    hasSelectedBody = (discovered ?? selectedAccessor) is { IsPublic: true, IsAbstract: false, IsStatic: false };
                    if (discovered != null && refs.SelectedReferenceMethod(discovered) is { } discoveredMethod)
                    {
                        if (phase == Phase.PhysicalBridges)
                            referencedMethod = discoveredMethod;
                        else
                            signatureParameters = refs.LinkMethodSignature(discoveredMethod, required: true).Parameters;
                    }
                }
                if (slotParams0 == null || slotParams0.Length != ps.Length) continue;
                if (refused != null && refused.Any(r => r)) continue;
                // A null PARAMETER fact is a slot this reader cannot state, and inventing one from the physical
                // signature is the derivation its silence exists to prevent — so the member is left alone.
                if (slotParams0.Any(t => t == null)) continue;
                // The late reference lookup returns the actual MethodDef header, including
                // when the selected declaration is reached through an inherited interface.
                var physicalSignature = physicalProjection != null || nativeOwner != null || phase == Phase.PhysicalBridges;
                // Both suspend entry points must close the projection on the reached physical application.
                var slotOwnerArguments = phase != Phase.DeclarationMoves && inheritedProjectionId != null
                    ? supArgs : accessorKind != null ? physicalSelectedArgs : sourceSlotArgs;
                var slotParams = slotParams0
                    .Select(t => SupertypeGraph.SubstOwnerTvs(DeclaredSlot(t, isValue, physical: physicalSignature),
                        slotOwnerArguments))
                    .ToArray();
                // A null RETURN fact is the opposite: the reader states a return only while it still says something a
                // call site completes (a carrier, or a physical type still holding a type variable), so `null` means
                // the slot's return is not one the erasure moved and the override's own return already IS it.
                // `compareTo(T): Int` is exactly that — the parameter is the whole divergence.
                var slotRet = slotRet0 == null
                    ? SupertypeGraph.SubstOwnerTvs(impl.Return, ownArgs)
                    : SupertypeGraph.SubstOwnerTvs(DeclaredSlot(slotRet0, isValue, physical: physicalSignature),
                        slotOwnerArguments);
                if (slotRet == null) continue;
                if (accessorKind != null) slotReturnsValue = slotRet0 != null && !IsVoid(slotRet0);
                // The CLR slot's own NAME. A referenced Kotlin interface that is `@ClrTypeAlias`'d onto a BCL one
                // fills a differently-named member (`compareTo` -> `CompareTo`), and the MethodImpl has to name the
                // member the interface actually declares.
                var descriptorOwner = accessorKind != null && inheritedProjectionId == null ? physicalSelectedSpec : spec;
                var selectedInterfaceMethod = nativeInterfaceSlot;
                var descriptorMember = selectedPhysicalMember ?? selectedAccessor?.Name ?? ownName;
                if (aliasedAccessor && selectedAccessor != null)
                {
                    var projectedOwner = inheritedDeclarer != null ? spec : (TypeNode.Fqn)(metadataProjection != null && nativeOwner?.IsInterface == true
                        ? BirTypeLowering.LowerSlot(descriptorOwner, metadataProjection, BirTypeLowering.PhysicalSlotRole.Owner)
                        : BirTypeLowering.LowerPhysicalType(descriptorOwner, new BirTypeLowering.PhysicalTypeContext(refs, isValue: isValue), typeArg: false));
                    if (refs.SelectAliasedPropertyOverride(selectedSpec, projectedOwner, selectedAccessor, out descriptorOwner, out _,
                            declaringArguments: accessorDeclarer.Args)
                            is not { } projectedAccessor) continue;
                    descriptorMember = projectedAccessor.Name;
                    if (phase == Phase.PhysicalBridges)
                    {
                        if (projectedAccessor.DeclaringType.IsInterface) selectedInterfaceMethod = projectedAccessor;
                        else nativeBaseMethod = projectedAccessor;
                        var signature = refs.LinkMethodSignature(projectedAccessor, required: true);
                        var projectedArgs = descriptorOwner.Args ?? [];
                        slotParams = signature.Parameters.Select(parameter => SupertypeGraph.SubstOwnerTvs(
                            SignatureValueTypes.Of(parameter), projectedArgs)).ToArray();
                        slotRet = SupertypeGraph.SubstOwnerTvs(SignatureValueTypes.Of(signature.Return), projectedArgs);
                        signatureParameters = null;
                        slotReturnsValue = !IsVoid(slotRet);
                    }
                }
                else if (accessorKind == null && nativeInterfaceSlot == null)
                {
                    // The override marker names the exact semantic declaration. A derived @ClrTypeAlias interface
                    // may redeclare that Kotlin member even though its physical CLR face only INHERITS the base slot
                    // (MutableList.add on IList<T>, whose actual declaration is ICollection<T>.Add(T): void). In that
                    // case the reference-surface MethodDef name is not a physical slot name. Consume the marker's
                    // exact @ClrIntrinsic binding when it has one, lower that declaration owner, and resolve the
                    // actual CLR declaration before authoring the table row. A marker whose physical face declares no
                    // such member is not this row; the transitive override closure supplies the base marker next.
                    var selectedDescriptorOwner = spec;
                    TypeNode[] selectionOwnerArgs = null;
                    var markerBinding = inheritedAliasBinding;
                    if (markerBinding == null && selectedSourceId != null)
                        refs.TryDeclarationClrBinding(o.DeclarationId ?? selectedSourceId, owner, out markerBinding);
                    if (markerBinding?.Intrinsic != null)
                    {
                        // `owner` remains the pristine Kotlin declaration identity so the exact lookup above can
                        // distinguish nullable constructed overloads. The MethodImpl descriptor belongs to the
                        // reached physical application, which may use a different element representation. In particular,
                        // Comparable<Int?> selects compareTo(Int?) semantically but implements the collapsed
                        // non-generic System.IComparable.CompareTo(object) face physically.
                        if (inheritedAliasTarget == null)
                        {
                            var materializedOwner = DescriptorApplication(owner, sameNativeDeclaration);
                            selectedDescriptorOwner = materializedOwner with { Args = materializedOwner.Args?.Select(argument =>
                                NullableGenericErasure.EraseArgument(argument, isValue)).ToArray() };
                        }
                        descriptorMember = markerBinding.Intrinsic;
                        selectionOwnerArgs = owner.Args?.Select(sourceMapping.Argument).Select(argument =>
                            BirTypeLowering.LowerPhysicalType(argument, new BirTypeLowering.PhysicalTypeContext(refs, isValue: isValue), typeArg: true)).ToArray();
                    }

                    var loweredOwner = BirTypeLowering.LowerPhysicalType(selectedDescriptorOwner,
                        new BirTypeLowering.PhysicalTypeContext(refs, isValue: isValue),
                        typeArg: false) as TypeNode.Fqn;
                    var isAlias = refs.IsAliasedOwner(selectedDescriptorOwner);
                    if (isAlias && loweredOwner is { DeclarationAssembly: null }
                        && loweredOwner.Name != selectedDescriptorOwner.Name)
                        loweredOwner = refs.BindAliasTarget(loweredOwner, refs.DeclaredClrAlias(selectedDescriptorOwner));
                    // An explicit alias selects a CLR face even if its target
                    // was produced by DotKt. Keep the reflected surface method
                    // only for unaliased Kotlin slots, not as the alias's target.
                    if (loweredOwner != null
                        && refs.ResolveNetType(loweredOwner) is { IsInterface: true } reflectedOwner
                        && (isAlias || !ReferenceMetadataReader.IsDotKtEmittedAssembly(reflectedOwner.Assembly)))
                    {
                        var usesSelectionFrame = selectionOwnerArgs != null
                            && selectionOwnerArgs.Length == (loweredOwner.Args?.Length ?? 0);
                        // Match the alias in its declaration's argument frame. The overriding
                        // body may accept a scalar or a constructed value instead of that slot.
                        var selectionParameters = usesSelectionFrame
                            ? slotParams0.Select(t => SupertypeGraph.SubstOwnerTvs(
                                DeclaredSlot(t, isValue, physical: physicalSignature), selectionOwnerArgs))
                            : slotParams;
                        var comparableParams = selectionParameters.Select(parameter => BirTypeLowering.LowerPhysicalType(
                            parameter, new BirTypeLowering.PhysicalTypeContext(refs, isValue: isValue), typeArg: false)).ToArray();
                        var metadataOwner = metadataProjection != null && loweredOwner.Args is { Length: > 0 }
                            && IsNativeSlotOwner(selectedDescriptorOwner, defs, refs)
                            ? (TypeNode.Fqn)BirTypeLowering.LowerSlot(selectedDescriptorOwner, metadataProjection,
                                BirTypeLowering.PhysicalSlotRole.Owner) : null;
                        selectedInterfaceMethod = ClrMemberResolution.ResolveAliasedInterfaceMethodByShape(
                                null, refs, loweredOwner, descriptorMember, methodArity, comparableParams,
                                MethodTypeParameterShapeKey(selectedSlotTypeParams,
                                    metadataOwner != null ? loweredOwner.Args : selectedSlotArgs, refs.WitnessConstraintKey),
                                out var declarationOwner, out var declarationMember,
                                out var physicalParams, out var physicalRet,
                                // Bindings such as Comparable deliberately collapse their owner arguments.
                                // Their existing physical selection remains authoritative.
                                usesSelectionFrame ? selectionOwnerArgs : null, emittedOwnerArgs: metadataOwner?.Args);
                        if (selectedInterfaceMethod == null) continue;
                        descriptorOwner = declarationOwner;
                        descriptorMember = declarationMember;
                        slotParams = phase == Phase.PhysicalBridges ? physicalParams.Select(SignatureValueTypes.Of).ToArray() : physicalParams;
                        slotRet = phase == Phase.PhysicalBridges ? SignatureValueTypes.Of(physicalRet) : physicalRet;
                        signatureParameters = null;
                        slotReturnsValue = !SignatureValueTypes.IsVoid(physicalRet);
                    }
                }
                // Property overrides carry their Kotlin identity in the override marker. An ordinary declaration may
                // already have adopted the referenced CLR slot name in DeclarationRename; keep using the explicit
                // pre-rename identity it handed off instead of reflecting meaning back out of that physical spelling.
                // This identity also becomes the round-trip carrier on an exact interface MethodImpl bridge.
                var sourceIdentity = impl.KotlinSourceMember ?? ownName;
                // A flattened property closure may name both a class body and an interface declaration. The actual
                // descriptor owner determines the CLR table kind, not the supertype currently being traversed.
                var descriptorIsInterface = accessorKind == null ? supIsInterface
                    : refs.IsInterfaceType(descriptorOwner);
                // Value adaptation and a MethodImpl signature have different owners. Close the
                // exact linked header on the selected declaring application; the value view above
                // cannot reconstruct the modifiers (including their order or nested placement).
                var selectedPhysicalMethod = (descriptorIsInterface ? selectedInterfaceMethod : nativeBaseMethod) ?? referencedMethod;
                var exact = phase == Phase.PhysicalBridges && selectedPhysicalMethod != null
                    ? refs.EmittedMethodSignature(selectedPhysicalMethod) : null;
                var declaringArguments = descriptorOwner.Args ?? [];
                TypeNode CloseExact(TypeNode type) => SupertypeGraph.SubstOwnerTvs(type, declaringArguments);
                // The earlier phases still adapt semantic values in their own source frame.
                TypeNode WithModifiers(TypeNode signature, TypeNode value) => signature is TypeNode.Mod modifier
                    ? new TypeNode.Mod(modifier.Req,
                        SupertypeGraph.SubstOwnerTvs(modifier.M, slotOwnerArguments),
                        WithModifiers(modifier.Of, value))
                    : value;
                var slotSignature = exact?.Parameters.Select(CloseExact).ToArray()
                    ?? signatureParameters?.Select((signature, index) => WithModifiers(signature, slotParams[index])).ToArray();
                // TypeNode equality is structural, including constructed generic
                // arguments. Only a signature-only fact displaced by the value
                // projection requires a separate result for the MethodDef.
                var signatureReturn = exact != null && exact.Return != SignatureValueTypes.Of(exact.Return)
                    ? CloseExact(exact.Return) : null;
                var body = selectedInterfaceMethod ?? referencedMethod;
                var slotHasDefault = descriptorIsInterface && (body == null ? hasSelectedBody : body.IsPublic && !body.IsAbstract && !body.IsStatic);
                // The semantic and native hierarchy walks may reach the same TypeDef through different
                // spellings. A physical MethodImpl must not bind again by the unqualified arity-free name.
                if (descriptorIsInterface && phase == Phase.PhysicalBridges)
                    descriptorOwner = refs.PhysicalInterfaceSlotOwner(descriptorOwner);
                if ((inheritedAliasTarget != null || appliedAliasSlots != null) && selectedInterfaceMethod is { } aliasSlot
                    && !(appliedAliasSlots ??= new()).Add((aliasSlot.Module, aliasSlot.MetadataToken, ApplicationKey(descriptorOwner)))) continue;
                var selectedDeclarationId = selectedClassDeclaration?.DeclarationId ?? inheritedProjectionId
                    ?? inheritedAliasTarget?.DeclarationId.OrDefault() ?? o.DeclarationId;
                var (declaredParameters, declaredReturn) = SelectedDeclaredSignature(refs, selectedDeclarationId, slotRet);
                fill(new SelectedSlot(selectedSpec, descriptorOwner, descriptorIsInterface, true, slotHasDefault,
                    accessorKind != null ? member : sourceIdentity, descriptorMember, accessorKind, slotParams, slotRet,
                    impl, selectedSlotTypeParams, slotReturnsValue && IsUnitValueSlot(slotRet), slotSignature,
                    nativeOwner != null && !descriptorIsInterface && slotRet0 != null
                        ? SupertypeGraph.SubstOwnerTvs(slotRet0, selectedArgs) : null,
                    SelectedReferencedDeclarationId: selectedDeclarationId,
                    DeclaredParameters: declaredParameters, DeclaredReturn: declaredReturn,
                    NativeInterfaceMethod: selectedInterfaceMethod,
                    NativeBaseMethod: nativeBaseMethod,
                    SelectedReferenceOverride: o,
                    AuthoredOwner: AuthoredOverrideOwner(o),
                    ReferencedMethod: referencedMethod, SignatureReturn: signatureReturn,
                    NativeBaseParameterViews: !lookupArgs.SequenceEqual(selectedSlotArgs)
                        ? slotParams0.Select(type => type is TypeNode.Tv { Scope: "type" } tv
                            ? lookupArgs[tv.I] : null).ToArray() : null));
                // Physical interface obligations are independent even when distinct MethodDefs have the same
                // closed signature. The consumer deduplicates the exact declaration and application.
                if (accessorKind == null && inheritedAliasTarget == null
                    && !(phase == Phase.PhysicalBridges && descriptorIsInterface && (selectedInterfaceMethod ?? referencedMethod) != null))
                    break;
            }
        }
    }

    // A projected class reached through an unscoped Kotlin owner: the edge's selected accessor declaration is the
    // base MethodDef itself, read from the reference row that declaration ID names.
    static System.Reflection.MethodInfo SelectedAliasedNativeProperty(System.Type open, TypeNode.Fqn owner, OverrideEdge edge,
        string accessorKind, int parameterCount, int methodArity, ReferenceMetadataIndex refs)
    {
        var id = edge.DeclarationId ?? throw new InvalidOperationException(
            $"bir2cir: projected base accessor '{owner.Name}.{edge.Member}' has no selected declaration");
        if (!refs.TrySelectedNullableDeclaration(owner, id, accessorKind, false, parameterCount, methodArity, out var selected)
            || refs.SelectedReferenceMethod(selected) is not { } method || method.DeclaringType != open) return null;
        return method is { IsVirtual: true, IsFinal: false } && (method.IsPublic || method.IsFamily || method.IsFamilyOrAssembly)
            ? method : null;
    }

    readonly record struct SelectedImplementer(OverrideMethod Method, TypeNode.Fqn AuthoredOwner);

    static SelectedImplementer? FindImplementer(OverrideOwner owner,
        IEnumerable<OverrideMethod> methods, string slotDeclarationId,
        string propertyName, string accessorKind, int methodArity, TypeNode[] slotParams, BirTypeParameter[] slotTypeParams,
        TypeNode[] slotOwnerArgs, TypeNode[] ownArgs,
        IReadOnlyDictionary<OverrideMethod,TypeNode[]> inheritedSignatures = null,
        BirTypeParameter[] semanticSlotTypeParams = null, Func<TypeNode,TypeNode,bool> carrierSeam = null,
        BirFunctionDeclaration slotSource = null, TypeNode.Fqn slotApplication = null,
        Func<TypeNode,TypeNode,bool> selectedApplication = null, Func<BirOverride,bool> reachesSourceApplication = null,
        InnerApplicationOrder sourceApplicationOrder = null)
    {
        SelectedImplementer? found = null;
        var ownerFrame = owner.Frame;
        var inheritedView = slotDeclarationId == null && slotSource?.FakeOverride.OrDefault() == true;
        var physical = slotSource?.LocalMethodDefinition;
        var generatedSlot = physical?.OverrideOrigin != null
            || slotDeclarationId == null && !inheritedView && physical?.CompilerOverrideKey != null;
        if (slotApplication == null || slotDeclarationId == null && !inheritedView && !generatedSlot) return null;
        var sourceDeclaration = SourceDeclarationId(slotDeclarationId);
        var kind = accessorKind switch { "get" => "getter", "set" => "setter", _ => "method" };
        foreach (var m in methods)
        {
            if (m.Static || m.PhysicalBridge) continue;
            if (propertyName != null)
            {
                if (!m.Property(out _, out var candidateKind) || candidateKind != accessorKind) continue;
            }
            else if (m.Property(out _, out _)) continue;
            if ((m.Arity) != methodArity) continue;
            // Generic constraints are part of a CLR MethodDef's implementation contract even when name, arity,
            // parameters, and return are otherwise identical. Kotlin's frontend has already selected the override;
            // compare that selected declaration's constraints in the two constructed owner frames so the A-bounded
            // slot cannot be attached to the B-bounded body (which makes the containing type unloadable).
            if (!SameSourceMethodTypeParameterShape(semanticSlotTypeParams ?? slotTypeParams,
                    semanticSlotTypeParams == null ? m.TypeParameters : SourceParameters(m),
                    slotOwnerArgs, ownArgs)) continue;
            if (!m.ParamsPresent || m.Parameters.Length != slotParams.Length) continue;
            var ps = m.Parameters;
            // A local internal declaration can override a virtual slot in the same assembly.
            if (m.Visibility is not (null or "public" or "protected" or "internal")) continue;
            TypeNode.Fqn authored = null;
            bool SelectAuthored()
            {
                var sources = m.Overrides.Where(edge => edge.Kind == kind && edge.DeclarationId == sourceDeclaration
                    && SupertypeGraph.SelectsLocalApplication(edge.Row, slotApplication, selectedApplication))
                    .Select(AuthoredOverrideOwner).Distinct().Take(2).ToArray();
                authored = sources.Length == 1 ? sources[0] : null;
                return sources.Length != 0;
            }
            var selected = inheritedView ? SelectsInheritedLocalSlot(m, slotSource, slotApplication, kind, selectedApplication, sourceApplicationOrder)
                : generatedSlot ? SelectsGeneratedLocalSlot(m, physical, slotApplication, kind, selectedApplication, reachesSourceApplication, sourceApplicationOrder)
                : SelectAuthored();
            if (!selected) continue;
            // Every position must either already BE the slot or differ from it exactly where the slot was erased —
            // the only positions an override is free to narrow, and so the only ones whose types legitimately differ.
            var ok = true;
            TypeNode[] inheritedSignature = null;
            inheritedSignatures?.TryGetValue(m, out inheritedSignature);
            for (var i = 0; i < ps.Length && ok; i++)
            {
                var t = inheritedSignature?[i] ?? ps[i].SelectionSignature ?? ps[i].Type;
                var declared = t == null ? null : SupertypeGraph.SubstOwnerTvs(t, ownArgs);
                ok = declared != null && (ErasureAligned(slotParams[i], declared)
                    // The inherited accessor has a source selection signature. Match it
                    // as a source declaration, including platform types inside type arguments.
                    || inheritedSignature != null && propertyName != null
                        && ReferenceMetadataIndex.SourceDeclarationDescribesCall(slotParams[i], declared)
                    || carrierSeam?.Invoke(slotParams[i], declared) == true
                    || IsCompanionScalarSeam(slotParams[i], declared)
                    || SameSourceRepresentationVariables(slotParams[i], declared, ownerFrame)
                    || SameSourceFunctionRepresentation(slotParams[i], declared, ownerFrame));
            }
            if (!ok) continue;
            if (found != null) return null;   // ambiguous overload set: never guess which declaration owns the slot
            found = new(m, authored);
        }
        return found;
    }

    static TypeNode OverrideLineageType(TypeNode type)
        => SourceDeclarationSignature.RewriteType(type, named => named with { Classifier = null });

    // An inherited view has no source declaration of its own. Its identity is the selected view application
    // and the scoped targets it reaches. Compare in the source frame, not the CLR storage-expanded frame.
    static bool SelectsInheritedLocalSlot(OverrideMethod body, BirFunctionDeclaration slot, TypeNode.Fqn application,
        string kind, Func<TypeNode,TypeNode,bool> selectedApplication, InnerApplicationOrder sourceApplicationOrder = null)
    {
        if (application == null || slot.Overrides.OrDefault() is not { Length: > 0 } lineage) return false;
        foreach (var edge in body.Overrides)
        {
            if (edge.Kind != kind || edge.Owner is not TypeNode.Fqn selected
                || !SupertypeGraph.SelectsLocalApplication(edge.Row, application, selectedApplication)) continue;
            if (SameInheritedLineage(edge.Row, lineage, selected, sourceApplicationOrder)) return true;
        }
        return false;
    }

    static bool SelectsGeneratedLocalSlot(OverrideMethod body, MethodDefinitionIdentity slot,
        TypeNode.Fqn application, string kind, Func<TypeNode,TypeNode,bool> selectedApplication,
        Func<BirOverride,bool> reachesSourceApplication, InnerApplicationOrder sourceApplicationOrder = null)
    {
        foreach (var edge in body.Overrides)
        {
            if (edge.Kind != kind || edge.Owner is not TypeNode.Fqn { DeclarationAssembly: null } selected) continue;
            if (slot.CompilerOverrideKey is { } key && edge.PhysicalDeclarationId == key
                && SupertypeGraph.SelectsLocalApplication(edge.Row, application, selectedApplication)) return true;
            if (slot.OverrideOrigin is { } origin && selected.Name == origin.Owner
                && (application.Name == origin.Owner
                    ? SupertypeGraph.SelectsLocalApplication(edge.Row, application, selectedApplication)
                    : reachesSourceApplication?.Invoke(edge.Row) == true)
                && (origin.DeclarationId is { } declaration ? edge.DeclarationId == declaration
                    : SameInheritedLineage(edge.Row, origin.Lineage, selected, sourceApplicationOrder))) return true;
        }
        return false;
    }

    static bool SameInheritedLineage(BirOverride edge, BirOverride[] lineage, TypeNode.Fqn selected,
        InnerApplicationOrder sourceApplicationOrder = null)
    {
        if (edge.InheritedTargets.OrDefault() is not { Length: > 0 } targets) return false;
        // Compare both lineage rows before their declaring applications
        // were projected. A closed argument can need a carrier even when
        // the corresponding open type variable has none. When a target
        // retains its source frame, close it on that same application.
        if (targets.Any(target => target.SourceOverrideApplication != null))
            selected = edge.SourceOverrideApplication ?? selected;
        var arguments = sourceApplicationOrder?.DeclarationArguments(selected) ?? selected.Args ?? [];
        TypeNode Close(TypeNode owner) => SupertypeGraph.SubstOwnerTvs(owner, arguments);
        var expected = lineage.SelectMany(row => row.InheritedTargets.OrDefault() is { Length: > 0 } inherited
            ? inherited.Select(target => InheritedTargetKey(target, Close(target.SourceOverrideApplication ?? target.Owner.OrDefault())))
            : new[] { LineageKey(Close(row.SourceOverrideApplication ?? row.Owner.OrDefault()), row.DeclarationId.OrDefault(),
                row.NativeMethodKey.OrDefault(), row.IteratorProtocol.OrDefault(), row.NativeEvent.OrDefault()) }).ToHashSet();
        return expected.Count != 0 && !expected.Contains(default)
            && expected.SetEquals(targets.Select(target => InheritedTargetKey(target, target.SourceOverrideApplication ?? target.Owner.OrDefault())));
    }

    static (string Owner, string Role, string Key, string Remove) InheritedTargetKey(BirInheritedOverrideTarget target, TypeNode owner)
        => LineageKey(owner, target.DeclarationId.OrDefault(), target.NativeMethodKey.OrDefault(),
            target.IteratorProtocol.OrDefault(), target.NativeEvent.OrDefault());

    static (string Owner, string Role, string Key, string Remove) LineageKey(TypeNode owner, string declaration,
        string native, string iterator, BirNativeEventBinding nativeEvent)
    {
        // A Kotlin function type also owns a selected declaration. Its
        // constructed receiver/parameter/result frame is stored as a Fn, not
        // a nominal CLR type. That frame alone cannot select a declaration.
        if (owner is not TypeNode.Fqn && !(owner is TypeNode.Fn && declaration != null)) return default;
        var key = SupertypeGraph.TypeKey(OverrideLineageType(owner));
        if (declaration != null) return (key, "kotlin", declaration, null);
        if (native != null) return (key, "native", native, null);
        if (iterator != null) return (key, "iterator", iterator, null);
        if (nativeEvent?.AddKey.OrDefault() is { } add && nativeEvent.RemoveKey.OrDefault() is { } remove)
            return (key, "event", add, remove);
        // The await marker describes a projection, not the selected protocol
        // or a CLR MethodDef. It cannot prove an inherited slot by itself.
        return default;
    }


    // An erased shape can group several claims, but only a carried edge on the
    // same constructed application can show that one claim overrides another.
    static TypeNode.Fqn AuthoredOverrideOwner(OverrideEdge edge)
        => (edge.Row?.SourceOverrideApplication ?? edge.Owner) as TypeNode.Fqn;

    static bool ShadowsBaseSlot(SelectedSlot nearer, SelectedSlot farther, IReadOnlyDictionary<string,Def> definitions,
        ReferenceMetadataIndex refs, InnerApplicationOrder sourceOrder, Func<TypeNode, TypeNode, bool> projected)
    {
        var selectedId = SourceDeclarationId(farther.SelectedReferencedDeclarationId ?? farther.SelectedLocal?.DeclarationId);
        if (selectedId == null || nearer.SelectedLocal == null || nearer.AuthoredOwner is not { } authored) return false;
        var kind = farther.PropertyAccessor switch { "get" => "getter", "set" => "setter", _ => "method" };
        // The selected edge's source application is own-first, unlike the
        // live hierarchy's already ordered, representation-expanded arguments.
        var arguments = sourceOrder?.DeclarationArguments(authored) ?? authored.Args ?? [];
        var destination = (TypeNode.Fqn)OverrideLineageType(farther.SemanticSpec);
        foreach (var edge in nearer.SelectedLocal.Overrides)
            if (edge.Kind == kind && edge.DeclarationId == selectedId
                && AuthoredOverrideOwner(edge) is { } from
                && SupertypeGraph.SubstOwnerTvs(from, arguments) is TypeNode.Fqn application
                && (farther.AuthoredOwner is { } target && OverrideLineageType(application) == OverrideLineageType(target)
                    || projected?.Invoke(application, farther.SemanticSpec) == true
                    || SupertypeGraph.Reaches((TypeNode.Fqn)OverrideLineageType(application), destination, definitions, refs)))
                return true;
        return false;
    }

    static string ResolveSlotName(OverrideMethod method, ReferenceMetadataIndex references)
        => DeclarationRename.ResolveSlot(method.Source, references);
}
