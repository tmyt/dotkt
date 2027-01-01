using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class FBoundStarProjectionErasure
{
    static BirFunctionDeclaration InterfaceSlotSource(BirFunctionDeclaration method, string replacement,
        string semanticOwner, CarrierRealizationContext context, string sourceOwner = null)
    {
        var slot = new BirFunctionDeclaration {
            ExistentialCallable = ExistentialCallableRole.Slot,
            HostedGeneratedOrigin = HostedDefinitionOrigins.SelectedSource(method, method.DeclarationId.OrDefault()) is { } sourceId
                ? (sourceId, "ExistentialSlot") : null,
            // A method's storage proof can be split even if it never
            // mentions an owner variable. The erased slot and its forwarder
            // must retain the same selected declaration frame.
            MaterialFrameOrigin = method.TypeParams.OrEmpty().Length != 0 ? method.DeclarationId.OrDefault() : null,
            HasNativeOverrideSlot = method.HasNativeOverrideSlot || method.RequiresClrOverride.OrDefault(),
            Name = replacement ?? method.Name.OrDefault(), Static = false, Override = false,
            Virtual = true, Abstract = true, Vis = "public",
            Params = EraseParamsSource(method.Params.OrDefault(), method.Name.OrDefault() ?? "<unnamed>", context),
            Ret = BirGraphValue.CopyType(EraseOwnerTv(method.Ret.OrDefault() ?? new TypeNode.Fqn("kotlin.Unit"), context.Owners, context.References)),
            Body = Array.Empty<IBirStatement>(), Attrs = Array.Empty<BirAttribute>(),
        };
        if (method.TypeParams.OrEmpty().Length > 0)
            slot.TypeParams = EraseOwnerTypeParamConstraintsSource(method, semanticOwner, context);
        if (replacement == null && method.ExplicitClrName.HasValue) slot.ExplicitClrName = method.ExplicitClrName;
        var sourceIdentity = method.DeclarationId.OrDefault();
        if (sourceIdentity != null)
        {
            var slotIdentity = ExistentialSlotIdentity(sourceIdentity, semanticOwner);
            if (method.LocalMethodDefinition?.ProjectedField is { PublishedExecutableId: { } field })
            {
                RuntimeMethodDefinitions.IdentityOf(slot).GeneratedFrom = (MethodRole.Projection, field);
                RoundtripMetadata.PublishPhysicalMethodDefinition(slot, slotIdentity);
            }
            else
            {
                slot.DeclarationId = slotIdentity;
                slot.DeclarationSourceName = method.DeclarationSourceName.HasValue
                    ? method.DeclarationSourceName : SourceSemanticMemberName(method);
            }
        }
        else if (RoundtripMetadata.SelectedOverrideIds(method) is { Length: > 0 } selected)
        {
            sourceIdentity = DeclarationIdentityBinding.InheritedProjectionId(semanticOwner, selected);
            RoundtripMetadata.PublishPhysicalMethodDefinition(slot, ExistentialSlotIdentity(sourceIdentity, semanticOwner));
        }
        if (KotlinPropertyAccessors.TryIdentity(method, out var property, out var accessor))
        {
            var association = method.PropertyAssociation.OrDefault()
                ?? throw new InvalidOperationException($"property accessor '{method.Name.OrDefault()}' has no source association");
            slot.PropertyName = property; slot.PropertyAccessor = accessor; slot.PropertyAssociation = association;
            slot.KotlinPropertyAccessorCarrier = new EventPropertySourceFacts { Name = property, Kind = accessor, Association = association };
        }
        else if (replacement != null || sourceIdentity != null)
        {
            slot.ExistentialSourceMember = SourceSemanticMemberName(method);
            RoundtripMetadata.AddSourceMethodIdentity(slot, method.DeclarationSourceName.OrDefault() ?? SourceSemanticMemberName(method)
                ?? throw new InvalidOperationException("existential interface slot has no source method name"), sourceIdentity);
        }
        if (method.Mods.HasValue) slot.Mods = (BirModifiers)method.Mods.Value.DeepClone();
        RuntimeMethodDefinitions.IdentityOf(slot).OverrideOrigin = new(sourceOwner ?? semanticOwner,
            method.DeclarationId.OrDefault(), method.DeclarationId.HasValue ? []
                : method.Overrides.OrEmpty().Select(edge => (BirOverride)edge.DeepClone()).ToArray());
        CopyResultFactsSource(method, slot, context);
        return slot;
    }

    // The retained fake override is a public CLR view, not a new Kotlin declaration.
    // Publish both exact MethodDefs from the same selected override applications.
    static void PublishNativeCarrierSlot(BirFunctionDeclaration view, BirFunctionDeclaration slot, string owner)
    {
        if (!view.FakeOverride.OrDefault() || !view.Abstract.OrDefault() || view.DeclarationId.HasValue
            || view.RoundtripDeclarationIdentity.HasValue || slot.RoundtripDeclarationIdentity.HasValue) return;
        var applications = view.Overrides.OrEmpty()
            .Where(edge => edge.NativeMethodKey.HasValue
                && edge.Owner.OrDefault() is TypeNode.Fqn { DeclarationAssembly: not null })
            .Select(edge => {
                var key = edge.NativeMethodKey.Value;
                return key.Length + ":" + key + SupertypeGraph.TypeKey(edge.Owner.Value);
            }).Distinct(StringComparer.Ordinal).OrderBy(key => key, StringComparer.Ordinal).ToArray();
        if (applications.Length == 0) return;
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            owner.Length + ":" + owner + string.Concat(applications.Select(application => application.Length + ":" + application))));
        var identity = DeclarationIdentityBinding.PhysicalOnlyId(Convert.ToHexString(hash), DeclarationIdentityBinding.NativeViewRole);
        RoundtripMetadata.PublishPhysicalMethodDefinition(view, identity);
        RuntimeMethodDefinitions.IdentityOf(slot).GeneratedFrom = (MethodRole.Projection, identity);
        RoundtripMetadata.PublishPhysicalMethodDefinition(slot, ExistentialSlotIdentity(identity, owner));
    }

    static BirFunctionDeclaration BridgeMethodSource(Owner owner, BirFunctionDeclaration method,
        BirFunctionDeclaration selectedSlot, CarrierRealizationContext context, string bridgeName,
        TypeNode.Fqn callOwner = null, string slotMemberName = null, SourceReferenceContract referenceContract = null,
        TypeNode.Fqn slotOwner = null)
    {
        var originalParams = method.Params.OrEmpty();
        var display = owner.Name + "." + (method.Name.OrDefault() ?? "<unnamed>");
        var parameters = EraseParamsSource(originalParams, display, context);
        if (referenceContract != null) RestoreReferenceParametersSource(originalParams, parameters);
        var arguments = new List<IBirExpression>();
        var signature = new List<TypeNode>();
        for (var index = 0; index < originalParams.Length; index++)
        {
            var parameter = originalParams[index];
            var type = RequiredParamTypeSource(parameter, index, display);
            IBirExpression value = new BirLocal { Binding = parameters[index].Binding };
            if (ContainsOwnerTv(type) && SignatureValueTypes.Of(type) is not TypeNode.ByRef)
                value = new BirCast { Type = BirGraphValue.CopyType(type), E = OptionalField<IBirExpression>.Of(value), _exactBridgeCast = true };
            arguments.Add(value); signature.Add(BirGraphValue.CopyType(type));
        }
        var originalRet = method.Ret.OrDefault() ?? new TypeNode.Fqn("kotlin.Unit");
        var call = ClrMemberResolution.LocalForwardingCall(callOwner ?? new TypeNode.Fqn(owner.Name,
                Enumerable.Range(0, owner.Arity).Select(index => (TypeNode)new TypeNode.Tv("type", index)).ToArray()),
            method, method.Virtual.OrDefault() || method.Abstract.OrDefault(), arguments.ToArray(), signature.ToArray(),
            BirGraphValue.CopyType(method.SuspendRet.OrDefault() ?? originalRet)) with { _exactExistentialBridgeOwnerCall = true };
        if (method.TypeParams.OrEmpty().Length > 0)
            call.TypeArgs = Enumerable.Range(0, method.TypeParams.Value.Length).Select(index => (TypeNode)new TypeNode.Tv("method", index)).ToArray();
        if (method.Mods.OrDefault()?.Suspend.OrDefault() == true) call.SuspendCall = true;
        var result = BirGraphValue.CopyType(EraseOwnerTv(originalRet, context.Owners, context.References));
        var bridge = new BirFunctionDeclaration {
            ExistentialCallable = ExistentialCallableRole.Forwarder,
            MaterialFrameOrigin = selectedSlot.MaterialFrameOrigin,
            HostedGeneratedOrigin = HostedDefinitionOrigins.SelectedSource(method, method.DeclarationId.OrDefault()) is { } sourceId
                ? (sourceId, "ExistentialForwarder") : null,
            HasNativeOverrideSlot = method.HasNativeOverrideSlot || method.RequiresClrOverride.OrDefault(),
            Name = bridgeName,
            Static = false, Override = false, Virtual = true, Abstract = false,
            Vis = "private", Params = parameters, Ret = result,
            Body = new IBirStatement[] { originalRet is TypeNode.Fqn { Name: "kotlin.Unit" }
                ? new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of(call) }
                : new BirReturn { Value = OptionalField<IBirExpression>.Of(call) } },
            Attrs = Array.Empty<BirAttribute>(), Generated = true, PhysicalSlotBridge = true,
        };
        var slotTypeParams = selectedSlot.TypeParams.OrEmpty();
        if (slotTypeParams.Length > 0) bridge.TypeParams = slotTypeParams.Select(parameter => (BirTypeParameter)parameter.DeepClone()).ToArray();
        else if (method.TypeParams.OrEmpty().Length > 0) bridge.TypeParams = method.TypeParams.Value.Select(parameter => (BirTypeParameter)parameter.DeepClone()).ToArray();
        var implementation = new BirMethodImpl {
            Owner = BirGraphValue.CopyType(referenceContract?.Owner ?? slotOwner ?? new TypeNode.Fqn(owner.ErasedName)),
            Member = slotMemberName ?? bridge.Name.OrDefault(), Arity = method.TypeParams.OrEmpty().Length,
            Params = parameters.Select(FunctionSignatureIdentity.SignatureType).ToArray(), Ret = BirGraphValue.CopyType(result),
            LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(selectedSlot),
        };
        if (slotTypeParams.Length > 0) implementation.TypeParams = slotTypeParams.Select(parameter => (BirTypeParameter)parameter.DeepClone()).ToArray();
        bridge.ClrInterfaceImpls = new[] { implementation };
        DeclarationSignatureIdentity.RecordSelectedImplementationSlot(bridge, selectedSlot);
        if (context.Definition(owner).Kind.OrDefault() == "interface") bridge.ClrInterfaceSlotBridge = true;
        if (method.Mods.HasValue) bridge.Mods = (BirModifiers)method.Mods.Value.DeepClone();
        CopyResultFactsSource(method, bridge, context);
        return bridge;
    }

    static TypeNode RequiredParamTypeSource(BirParameter parameter, int index, string display) => parameter.Type.OrDefault()
        ?? throw new NotSupportedException($"bir2cir: star-projection erasure: parameter `{parameter.Name.OrDefault() ?? "p" + index}` of `{display}` carries no type — an earlier lowering dropped it.");

    static BirParameter[] EraseParamsSource(BirParameter[] parameters, string display, CarrierRealizationContext context)
    {
        return (parameters ?? Array.Empty<BirParameter>()).Select((parameter, index) => {
            var copy = ExecutableLocalBindings.Instantiate(parameter);
            var original = RequiredParamTypeSource(parameter, index, display);
            var erased = EraseOwnerTv(original, context.Owners, context.References);
            if (TypeNode.ToJson(erased) != TypeNode.ToJson(original) && !copy.KotlinType.HasValue)
                copy.KotlinType = BirGraphValue.CopyType(original);
            copy.Type = BirGraphValue.CopyType(erased);
            if (copy.FunctionSignatureType.HasValue)
                copy.FunctionSignatureType = BirGraphValue.CopyType(EraseOwnerTv(copy.FunctionSignatureType.Value, context.Owners, context.References));
            // A signature marker identifies a declaration, not a stored
            // value. Keep its TypeDef and rebind only its free variables
            // when the existential slot has no enclosing generic frame.
            DeclarationSignatureIdentity.RewriteParameterFacts(copy, type =>
                CapturedGenericInvocation.Map(type, v => v.Scope == "type" ? new TypeNode.Fqn("object") : v));
            return copy;
        }).ToArray();
    }

    static BirTypeParameter[] EraseOwnerTypeParamConstraintsSource(BirFunctionDeclaration method, string semanticOwner,
        CarrierRealizationContext context)
    {
        var ownerParameters = context.Owners.TryGetValue(semanticOwner, out var owner) ? context.Definition(owner).TypeParams.OrDefault() : null;
        var binding = context.Bindings.GetCapturedSource(method);
        return method.TypeParams.Value.Select((parameter, index) => {
            var copy = (BirTypeParameter)parameter.DeepClone();
            if (!parameter.Constraints.HasValue) return copy;
            var erased = new List<TypeNode>();
            TypeNode ProjectBound(TypeNode source, TypeNode target) =>
                IsRepresentationCompanion(method.NullableRepresentationFrame.OrDefault(), index) ? target
                    : context.Projection.PreserveReferenceBound(copy, source, target);
            foreach (var original in parameter.Constraints.Value)
            {
                var physical = context.NativeProofs.IsPhysicalConstraint(binding, index, original);
                var bound = context.Projection.Rewrite(original, boundDeclaration: physical);
                if (ContainsOwnerTv(bound) || OwnerConstrainedMethodLowering.HasConstructedDependency(bound, "method", index,
                    method.NullableRepresentationFrame.OrDefault(), context.References))
                {
                    if (PhysicalBoundClassifier(bound, context.Projection) is { } classifier && !erased.Contains(classifier))
                        erased.Add(ProjectBound(original, classifier));
                    foreach (var consequence in ContainsOwnerTv(bound)
                        ? OwnerConstrainedMethodLowering.IndependentBounds(bound, ownerParameters,
                            type => PhysicalBoundClassifier(type, context.Projection)) : Enumerable.Empty<TypeNode>())
                        if (!IsReferenceRoot(consequence, context.References) && !erased.Contains(consequence)) erased.Add(consequence);
                    continue;
                }
                var result = physical ? bound : EraseOwnerTv(bound, context.Owners, context.References);
                if (!IsReferenceRoot(result, context.References, physicalTypes: physical)) erased.Add(ProjectBound(original, result));
            }
            foreach (var proof in context.NativeProofs.Bounds(binding, index).Where(proof => !ContainsOwnerTv(proof)))
                if (!erased.Any(row => context.References.PhysicalConstraintType(row) == context.References.PhysicalConstraintType(proof))) erased.Add(proof);
            copy.Constraints = erased.DistinctBy(context.References.PhysicalConstraintType).Select(BirGraphValue.CopyType).ToArray();
            return copy;
        }).ToArray();
    }

    static void CopyResultFactsSource(BirFunctionDeclaration source, BirFunctionDeclaration target, CarrierRealizationContext context)
    {
        OptionalField<TypeNode> Project(OptionalField<TypeNode> fact) => fact.HasValue
            ? OptionalField<TypeNode>.Of(BirGraphValue.CopyType(EraseOwnerTv(fact.Value, context.Owners, context.References))) : default;
        target.SuspendRet = Project(source.SuspendRet);
        target.SuspendTaskResult = Project(source.SuspendTaskResult);
        target.SuspendResult = Project(source.SuspendResult);
        target.NullableGenericRet = Project(source.NullableGenericRet);
        target.NullableGenericSuspendRet = Project(source.NullableGenericSuspendRet);
        target.RetSuspendFnTypePre = Project(source.RetSuspendFnTypePre);
        target.RetKotlinType = Project(source.RetKotlinType);
    }
}
