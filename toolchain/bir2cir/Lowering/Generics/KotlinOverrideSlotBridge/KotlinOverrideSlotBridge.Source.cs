using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using Def = SupertypeGraph.Def;

static partial class KotlinOverrideSlotBridge
{
    sealed record SlotFit(Fit[] Parameters, Fit Return);
    static SlotFit AssessFit(OverrideMethod impl, TypeNode[] ownArgs, TypeNode[] slotParams, TypeNode slotRet,
        bool unitValueReturn, TypeNode[] slotSignature, bool supIsInterface, bool referencedSlot,
        TypeNode.Fqn descriptorSpec, string propertyAccessor, Phase phase, bool inheritedImplementation,
        ValueTypeOracle isValue, ReferenceMetadataIndex refs, IReadOnlySet<string> localTypeNames,
        NullableRepresentationTypes sourceMapping, Func<TypeNode,TypeNode> PhysicalSlotType,
        Func<TypeNode,TypeNode,bool> CarrierParameterSeam, Func<TypeNode,TypeNode,bool> CanForwardPhysicalValue,
        Func<TypeNode,bool> canPassAsObject, Func<TypeNode,TypeNode,bool> canForwardClassReturn,
        Func<bool> existingAlreadyOwns, Func<bool> covariantAlreadyOwns, Func<TypeNode,bool> hasClassifier = null,
        BirTypeLowering.PhysicalTypeContext nativeMetadata = null, TypeNode[] nativeBaseParameterViews = null,
        TypeNode[] slotDeclaredParameters = null, TypeNode slotDeclaredReturn = null, bool refBuild = false)
    {
        var declParams = impl.Parameters;
        var declRet = impl.Return;
        if (!impl.ParamsPresent || declRet == null || declParams.Length != slotParams.Length) return null;
        var differingSuspendResult = phase == Phase.SuspendValueBridges && impl.Suspend
            && !BirTypeLowering.SamePhysicalSlotType(slotRet,
                SupertypeGraph.SubstOwnerTvs(declRet, ownArgs),
                new BirTypeLowering.PhysicalTypeContext(refs, refBuild: refBuild, isValue: isValue, localTypes: localTypeNames),
                returnPosition: true);
        if (phase == Phase.SuspendValueBridges
            && !(differingSuspendResult
                || impl.Suspend && (unitValueReturn || !IsVoid(slotRet)) && IsUnit(declRet)
                    && !impl.ReturnsValue)) return null;
        if (phase == Phase.PhysicalBridges && existingAlreadyOwns?.Invoke() == true) return null;

        Fit Compare(TypeNode target, TypeNode source, bool result, TypeNode targetDeclared)
        {
            if (nativeMetadata == null)
                return Classify(target, source, refs, isValue, result, referencedSlot, hasClassifier, targetDeclared);
            // A metadata MethodDef needs no runtime conversion. Match its emitted signature to
            // the already selected native declaration, retaining the authored row when they differ.
            var role = result && !impl.ReturnsValue ? BirTypeLowering.PhysicalSlotRole.Return : BirTypeLowering.PhysicalSlotRole.Value;
            var emitted = BirTypeLowering.LowerSlot(source, nativeMetadata, role);
            return TypeNodeDataEquality.Equal(BirTypeLowering.CanonicalPhysicalSlotType(emitted),
                BirTypeLowering.CanonicalPhysicalSlotType(target)) ? Fit.Same : Fit.Bridge;
        }
        var fit = new Fit[slotParams.Length];
        for (var i = 0; i < slotParams.Length; i++)
        {
            var declT = declParams[i].Type;
            if (declT == null) { fit = null; break; }
            var slotDeclared = slotDeclaredParameters?.Length == slotParams.Length ? slotDeclaredParameters[i] : null;
            fit[i] = Compare(slotParams[i], SupertypeGraph.SubstOwnerTvs(declT, ownArgs), false, slotDeclared);
            // The selected native MethodDef declares this exact bare owner variable.
            // Its CLR base instantiation supplies the incoming type; the bridge
            // checks that value against the actual Kotlin override parameter.
            if (fit[i] == Fit.Foreign && nativeBaseParameterViews?[i] is { } view
                && Compare(view, SupertypeGraph.SubstOwnerTvs(declT, ownArgs), false, slotDeclared) == Fit.Same
                && canPassAsObject(declT) && canPassAsObject(slotParams[i])) fit[i] = Fit.Bridge;
            if (fit[i] == Fit.Foreign && SameSourceRepresentationVariables(slotParams[i],
                    SupertypeGraph.SubstOwnerTvs(declT, ownArgs), sourceMapping.OwnerFrame))
                fit[i] = Fit.Bridge;
            if (fit[i] == Fit.Foreign && SameSourceFunctionRepresentation(slotParams[i],
                    SupertypeGraph.SubstOwnerTvs(declT, ownArgs), sourceMapping.OwnerFrame))
                fit[i] = Fit.Bridge;
            // The selected override may join an ordinary carrier slot to an exact native/generated slot,
            // or specialize a bare source T as G<X>. Preserve both declarations with an exact forwarder.
            if (fit[i] == Fit.Foreign && CarrierParameterSeam(slotParams[i],
                    SupertypeGraph.SubstOwnerTvs(declT, ownArgs))) fit[i] = Fit.Bridge;
            // A selected inherited implementation may accept an erased upper bound while the
            // interface redeclares a narrower argument. Forward the exact slot to that wider body,
            // boxing ordinary values but never native references or byref-like storage.
            if (fit[i] == Fit.Foreign && inheritedImplementation
                && (LowersToObject(SupertypeGraph.SubstOwnerTvs(declT, ownArgs), refs)
                        && canPassAsObject(slotParams[i])
                    || CanForwardPhysicalValue(PhysicalSlotType(slotParams[i]),
                        PhysicalSlotType(SupertypeGraph.SubstOwnerTvs(declT, ownArgs))))) fit[i] = Fit.Bridge;
            // Equal runtime function carriers do not imply equal CLR
            // signature discriminators. MethodImpl requires the selected
            // slot's modifier too; preserve the body row and forward from
            // a bridge carrying that exact selected signature.
            if (slotSignature?[i] is TypeNode.Mod { Req: false } slotIdentity
                && declParams[i].Signature is TypeNode bodyIdentity)
            {
                var declaredIdentity = SupertypeGraph.SubstOwnerTvs(
                    FunctionSignatureIdentity.DeclarationType(bodyIdentity), ownArgs);
                // The frontend has already selected this override. Equal value slots can be forwarded
                // unchanged. Compare the modifier TypeDefs in the reference universe: the selected PE
                // signature may name a scoped type while the body carries its lowered Kotlin function shape.
                // Different modifiers still need an exact bridge row.
                if (fit[i] == Fit.Same
                    && ClrMemberResolution.MethodImplComparisonType(PhysicalSlotType(slotIdentity.M), refs)
                        != ClrMemberResolution.MethodImplComparisonType(PhysicalSlotType(declaredIdentity), refs))
                    fit[i] = Fit.Bridge;
            }
            else if (fit[i] == Fit.Same
                && declParams[i].Signature != null)
            {
                // Specializing an ancestor's bare T as a Kotlin function adds a discriminator only to
                // the authored body. Even equal value carriers need a bridge to the unmodified base slot.
                fit[i] = Fit.Bridge;
            }
        }
        // A parameter difference this erasure did not create belongs to whatever pass did create it.
        if (fit == null || fit.Contains(Fit.Foreign)) return null;
        if (covariantAlreadyOwns?.Invoke() == true) return null;
        var retFit = unitValueReturn && IsVoid(declRet) && !impl.ReturnsValue
            ? Fit.Bridge
            : unitValueReturn && IsUnitValueSlot(declRet)
            // Both MethodDefs already return the Unit reference. A bridge over the
            // same virtual slot would dispatch back into itself.
            ? Fit.Same
            : Compare(slotRet, SupertypeGraph.SubstOwnerTvs(declRet, ownArgs), true, slotDeclaredReturn);
        // A materialized suspend bridge already constructs the Task it declares. A different result type
        // needs the selected completion body; rewriting just the return signature would leave invalid IL.
        if (phase == Phase.PhysicalBridges && retFit == Fit.Rewrite && impl.Source?.SuspendBridge.OrDefault() == true)
            return null;
        if (retFit == Fit.Foreign && SameSourceRepresentationVariables(slotRet,
                SupertypeGraph.SubstOwnerTvs(declRet, ownArgs), sourceMapping.OwnerFrame))
            retFit = Fit.Bridge;
        if (retFit == Fit.Foreign)
        {
            // A selected Nothing-returning override never produces a value.
            // It owes the same exact slot whether its base is local or imported.
            if (NodeType.IsNothing(declRet)) retFit = Fit.Bridge;
            // This is an already-selected Kotlin override. Adapt its completed
            // value to the class slot before constructing the invariant CLR Task.
            else if (!supIsInterface && phase == Phase.SuspendValueBridges && differingSuspendResult)
                retFit = Fit.Bridge;
            // Keep the erased Kotlin body; the native enumeration protocol can adapt this exact result.
            else if (phase == Phase.PhysicalBridges && supIsInterface && referencedSlot
                && NativeCursorResult(impl.Source?.RetKotlinType.OrDefault() ?? impl.Header?.RetKotlinType.OrDefault(),
                    declRet, slotRet, isValue, refs) != null)
                retFit = Fit.Bridge;
            else if (!supIsInterface && phase == Phase.PhysicalBridges
                && StringCharSequenceBridge.CanAdaptSlotReturn(SupertypeGraph.SubstOwnerTvs(declRet, ownArgs), slotRet))
                retFit = Fit.Bridge;
            // A source-selected covariant class override still owes the base's exact CLR slot,
            // including when the narrow override is abstract. Reuse the ordinary virtual forwarder
            // only when the actual physical return is assignable; Kotlin variance alone is no proof.
            else if (!supIsInterface && phase == Phase.PhysicalBridges && canForwardClassReturn(
                    PhysicalSlotType(SupertypeGraph.SubstOwnerTvs(declRet, ownArgs)),
                    referencedSlot && !refs.HasDotKtOwner(descriptorSpec)
                        ? slotRet : PhysicalSlotType(slotRet)))
                retFit = Fit.Bridge;
            else
            {
                // The covariance pass visits authored MethodDefs, not inherited implementation facts.
                // A frontend-selected inherited body therefore needs its exact interface adapter here,
                // including when only the return type differs. Keep the base declaration unchanged.
                if (!fit.Any(f => f is Fit.Bridge or Fit.Rewrite)
                    && !(supIsInterface && inheritedImplementation)
                    && !(referencedSlot && supIsInterface && propertyAccessor == "get")) return null;
                retFit = Fit.Bridge;
            }
        }


        return new(fit, retFit);
    }

    static void ApplyDeclarationEdits(OverrideMethod implementation, TypeNode[] ownArgs, TypeNode[] slotParameters,
        TypeNode slotReturn, SlotFit fit, Phase phase, ValueTypeOracle isValue,
        Func<TypeNode.Fqn,TypeNode[]> annotationArguments, TypeNode slotDeclaredReturn = null)
    {
        if (phase == Phase.DeclarationMoves && implementation.Suspend && fit.Return == Fit.Bridge
            && ErasureAligned(slotReturn, SupertypeGraph.SubstOwnerTvs(implementation.Return, ownArgs), slotDeclaredReturn))
            implementation.Source.SuspendTaskResult = slotReturn;
        var parameters = implementation.Parameters;
        for (var index = 0; index < slotParameters.Length; index++)
            if (fit.Parameters[index] == Fit.Rewrite)
                parameters[index].Move(slotParameters[index], implementation.Arity, isValue, annotationArguments);
        if (fit.Return == Fit.Rewrite) implementation.MoveReturn(slotReturn, isValue, annotationArguments);
    }

    // The declaration half spans every file: a selected base may be declared in a sibling file.
    public static void PropagateErasedSlots(IReadOnlyList<BirFileDeclaration> roots, ValueTypeOracle isValue,
        ReferenceMetadataIndex references, bool refBuild, GenericRepresentationPolicy representations, Func<TypeNode,bool> hasClassifier,
        IReadOnlyDictionary<string, Def> authoredHierarchy = null, SupertypeGraph.NullableEdgeProjections materializedEdges = null)
    {
        var definitions = SupertypeGraph.CollectSource(roots);
        var declarations = new Dictionary<string,IBirTypeDeclaration>(StringComparer.Ordinal);
        foreach (var declaration in roots.SelectMany(root => root.Types.OrEmpty()))
            if (declaration.Name.OrDefault() is string name) declarations[name] = declaration;
        var views = new OverrideViews(declarations);
        var frames = new SpellingOverlay<NullableRepresentationFrame>(references.Vocabulary.NullableFrames);
        foreach (var definition in definitions.Values)
            if (views.Owner(definition).Frame is { } frame) frames[definition.Name] = frame;
        var applications = new InnerApplicationFrames(roots, references).Project(frames, retainPhysicalOrder: true);
        var applicationOrder = new InnerApplicationOrder(roots, references);
        var localNames = definitions.Keys.ToHashSet(StringComparer.Ordinal);
        TypeNode[] AnnotationArguments(TypeNode.Fqn type) => BirTypeLowering.AnnotationArguments(type,
            new BirTypeLowering.PhysicalTypeContext(references, refBuild: refBuild, isValue: isValue, localTypes: localNames));
        foreach (var definition in definitions.Values.Where(value => value.Kind is "class" or "interface").ToArray())
        {
            var owner = views.Owner(definition);
            if (!owner.HasMethods) continue;
            var ownArguments = ClassOwnArgs(definition);
            var mapping = new NullableRepresentationTypes(owner.Frame, null, applications, isValue, policy: representations);
            var selectedApplication = SupertypeGraph.SelectedNullableInterfaceProjection(definition.Name, authoredHierarchy, references,
                materializedEdges, OverrideLineageType, definitions, includeBaseClasses: true, physicalOwnFirstOrder: applicationOrder);
            TypeNode Physical(TypeNode type) => BirTypeLowering.LowerPhysicalType(type,
                new BirTypeLowering.PhysicalTypeContext(references, refBuild: refBuild, isValue: isValue), typeArg: false);
            SelectSlots(owner, definitions, views, owner.Methods.ToArray(), ownArguments, isValue, references,
                Phase.DeclarationMoves, refBuild, null, mapping, representations, (_, _) => false, slot => {
                    var nativeSlot = slot.NativeInterfaceMethod ?? slot.NativeBaseMethod;
                    var declaringParameters = nativeSlot != null
                        ? nativeSlot.DeclaringType.GetGenericArguments().Select(references.SelectedNativeTypeParameter).ToArray()
                        : slot.Referenced
                            ? references.SourceOwnerParameters(slot.SemanticSpec).Rows
                            : views.Owner(definitions[slot.SemanticSpec.Name]).DeclaredParameters;
                    OwnerConstrainedMethodLowering.RecordOverride(slot.Implementation.Source, slot.TypeParameters,
                        slot.SemanticSpec.Args ?? Array.Empty<TypeNode>(), declaringParameters,
                        owner.DeclaredParameters, representations, slot.Referenced, nativeSlot != null);
                    var reimplements = slot.IsInterface && definition.Kind == "class"
                        && (ReachesFromDeclaredInterface(definition, slot.SemanticSpec, definitions, references)
                            || slot.Referenced && ReachesFromDeclaredPhysicalInterface(definition, slot.DescriptorSpec, definitions, references, isValue, null));
                    if (slot.IsInterface && definition.Kind == "class" && !reimplements && !slot.HasDefault) return;
                    var fit = AssessFit(slot.Implementation, ownArguments, slot.Parameters, slot.Return, slot.UnitValueReturn, slot.Signature,
                        slot.IsInterface, slot.Referenced, slot.DescriptorSpec, slot.PropertyAccessor, Phase.DeclarationMoves, false,
                        isValue, references, null, mapping, Physical, (_, _) => false, (_, _) => false, _ => false, (_, _) => false,
                        null, null, hasClassifier, slotDeclaredParameters: slot.DeclaredParameters, slotDeclaredReturn: slot.DeclaredReturn);
                    if (fit == null) return;
                    ApplyDeclarationEdits(slot.Implementation, ownArguments, slot.Parameters, slot.Return, fit, Phase.DeclarationMoves, isValue,
                        AnnotationArguments, slot.DeclaredReturn);
                    var needsSignatureBridge = fit.Parameters.Contains(Fit.Bridge) || fit.Return == Fit.Bridge;
                    var needsPropertySlot = slot.IsInterface && slot.PropertyAccessor != null
                        && slot.DescriptorMember != slot.Implementation.Name
                        && (definition.Kind != "class" || reimplements || slot.HasDefault);
                    if (!needsSignatureBridge && needsPropertySlot && definition.Kind != "interface")
                        // Only declaration shape is known here. Bind the MethodImpl after the
                        // implemented interface and its type arguments have their final storage.
                        slot.Implementation.SetVirtual();
                }, selectedLocalViewApplication: selectedApplication, sourceApplicationOrder: materializedEdges?.SourceOrder);
        }
    }
}
