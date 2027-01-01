using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class SuspendColdLowering
{
    internal sealed partial class SourceFunGen
    {
        BirParameter[] CloneNamedParameters() => _params.Select(parameter =>
            (BirParameter)_module.Transitions.CloneIndependent(parameter.Declaration)).ToArray();

        TypeNode ColdEntrySmTypeInst()
        {
            if (_smAllTps.Count == 0) return new TypeNode.Fqn(_smType);
            return new TypeNode.Fqn(_smType, Enumerable.Range(0, _ownerTypeParams.Count)
                .Select(index => (TypeNode)new TypeNode.Tv("type", index))
                .Concat(Enumerable.Range(0, _typeParams.Count).Select(index => (TypeNode)new TypeNode.Tv("method", index))).ToArray());
        }

        BirFunctionDeclaration ColdEntrySm()
        {
            var sm = ColdEntrySmTypeInst();
            var args = new List<IBirExpression>();
            var parameters = new List<TypeNode>();
            if (_isMember) { args.Add(new BirThis { Outer = true }); parameters.Add(_selfType); }
            foreach (var parameter in _params)
            {
                var argument = Local(parameter.Binding);
                if (parameter.Outer) argument.Outer = true;
                args.Add(argument);
                parameters.Add(parameter.ValueType);
            }
            args.Add(Local(_coldCompletion)); parameters.Add(ContAny());
            var state = Var(StateMachineLocal, sm,
                AllocateMachine(sm, parameters.Select(BirGraphValue.CopyType).ToArray(), args.ToArray()));
            var entry = ColdMethod(new IBirStatement[] {
                state,
                Ret(_module.InvokeSuspendInitialSlot.Call(Local(state), [new TypeNode.Nullable(AnyTn)],
                    [NullConst(AnyTn)], AnyTn, virtualDispatch: false)),
            });
            entry.ColdEntryMachine = (_smType, _ownerTypeParams.Count);
            return entry;
        }

        BirFunctionDeclaration ColdEntryDirect(IBirStatement[] body)
        {
            var statements = body.Select(statement => (IBirStatement)ReplaceCoroutineContextDirect((BirGraphValue)statement)).ToList();
            var last = SourceScopeBinding.LastExecutable(statements);
            if (IsUnitTn(_resultType) && (last < 0 || statements[last] is not BirReturn))
                statements.Add(Ret(UnitValue()));
            return ColdMethod(statements.ToArray());
        }

        BirFunctionDeclaration ColdMethod(IBirStatement[] body)
        {
            var method = new BirFunctionDeclaration {
                Name = _coldName, Static = !_isMember, Override = _memberOverride, Virtual = _memberVirtual,
                Abstract = false,
                Vis = _physicalSlotBridge || PrivateBodyEntry ? _physicalSlotVisibility ?? "private" : "public",
                Params = CloneNamedParameters().Append(new BirParameter {
                    Name = CompletionParameter, Type = ContAny(), Binding = _coldCompletion }).ToArray(),
                Ret = AnyTn, Body = body, Attrs = Array.Empty<BirAttribute>(), Generated = true,
            };
            ExecutableLocalBindings.Freshen(method);
            FinishColdDeclaration(method);
            return method;
        }

        BirFunctionDeclaration ColdEntryAbstract()
        {
            var method = ColdMethod(Array.Empty<IBirStatement>());
            method.Static = false; method.Virtual = true; method.Abstract = true;
            return method;
        }

        void PublishInheritedSuspendEntries(BirFunctionDeclaration task, BirFunctionDeclaration cold)
        {
            if (_declarationId != null || task.RoundtripDeclarationIdentity.HasValue || !_m.FakeOverride.OrDefault()) return;
            // Publish the physical pair without making the inherited projection
            // a source declaration participating in local override binding.
            var selected = _overrideMarkers.Where(marker => marker.DeclarationId.HasValue)
                .Select(marker => marker.DeclarationId.Value);
            var id = DeclarationIdentityBinding.InheritedProjectionId(_ownerClass, selected);
            RoundtripMetadata.PublishInheritedMethod(task, _ownerClass, selected.ToArray());
            RoundtripMetadata.PublishPhysicalMethodDefinition(cold, id + "|cold");
            RuntimeMethodDefinitions.IdentityOf(cold).GeneratedFrom = (MethodRole.Continuation, id);
            // These MethodDefs now own the physical slots. They are not
            // source declarations, but late bridges still need the view's
            // selected lineage instead of inferring an override from a name.
            var origin = new ProjectedOverrideOrigin(_ownerClass, null, _overrideMarkers);
            RuntimeMethodDefinitions.IdentityOf(task).OverrideOrigin ??= origin;
            RuntimeMethodDefinitions.IdentityOf(cold).OverrideOrigin ??= origin;
        }

        BirFunctionDeclaration ColdEntryStub(string reason) => ColdMethod(UnsupportedThrowBody(
            $"{(_ownerClass ?? _fileClass)}.{_name}: {reason} — this suspend fun is not supported by bir2cir's cold-lowering."));

        IBirStatement[] UnsupportedThrowBody(string message) => new IBirStatement[] {
            new BirThrow { Value = ClrMemberResolution.Authored(_refs, new BirNewClr {
                Type = ClrMemberResolution.CoreOwner(_refs, "System.NotSupportedException"),
                ArgTypes = new TypeNode[] { new TypeNode.Fqn("kotlin.String") },
                Args = new IBirExpression[] { new BirConstant { Type = new TypeNode.Fqn("kotlin.String"), Value = new BirLiteral.TextLiteral(message) } } }) },
        };

        void FinishColdDeclaration(BirFunctionDeclaration method)
        {
            if (_m.LocalMethodDefinition is { } selected)
                method.LocalMethodDefinition = _module.ColdDefinitionOf(selected);
            if (_typeParams.Count > 0) method.TypeParams = _methodTypeParamDecls.Select(parameter => (BirTypeParameter)parameter.DeepClone()).ToArray();
            CarrySourceDeclaration(method);
            CarryOverrideMarkers(method, true);
            CarryPhysicalSlotFacts(method, true);
            if (_declarationId != null)
            {
                method.DeclarationId = _declarationId + "|cold";
                if (PrivateBodyEntry)
                    method.LocalBodyEntry = _m.LocalBodyEntry.Value with { Id = method.DeclarationId.Value };
                if (_m.NullableRepresentationFrame.OrDefault() is { } frame)
                    method.ColdRepresentation = (_declarationId, frame);
                method.DeclarationSourceName = _declarationSourceName
                    ?? throw new InvalidOperationException("suspend declaration identity has no frontend source name");
            }
            _methodProjections.Add(new(_m, method));
        }

        void CarryOverrideMarkers(BirFunctionDeclaration method, bool coldEntry = false)
        {
            method.SourceCallableVirtual = _m.SourceCallableVirtual;
            method.OwnerDependentSourceSlots = _m.OwnerDependentSourceSlots;
            method.HasNativeOverrideSlot = _m.HasNativeOverrideSlot;
            // Implementing a Kotlin interface requires a CLR slot even for a
            // final override. Neither suspend entry is a second override point.
            if (_m.Mods.OrDefault() is { } mods && mods.Override.OrDefault() && !mods.Open.OrDefault() && !_memberAbstract)
                method.ClrFinal = true;
            if (_overrideMarkers.Length == 0) return;
            var markers = _overrideMarkers.Select(marker => (BirOverride)marker.DeepClone()).ToArray();
            if (coldEntry)
                foreach (var marker in markers)
                    if (marker.DeclarationId.OrDefault() is { } source)
                    {
                        var refs = _module.References;
                        marker.PhysicalDeclarationId = refs?.SelectedSuspendEntry(marker.Owner.OrDefault(), source) is { } hot
                            ? ReferenceMetadataReader.ReadMethodDefinitionId(refs.ReferenceColdEntry(hot))
                            : source + "|cold";
                    }
            method.Overrides = markers;
            // Each entry implements the corresponding entry of the selected source
            // declaration. A generated carrier forwarder is not another source override.
            var isSourceOverride = _m.SourceCallableVirtual && !_physicalSlotBridge
                && _m.ExistentialCallable != ExistentialCallableRole.Forwarder
                || DeclarationIdentityBinding.IsInheritedAwaitProjection(_declarationId);
            // An inherited implementation forwarder is not an authored virtual.
            // It still owns the selected relations explicitly recorded at synthesis.
            var selected = markers.Where(edge => edge.DeclarationId.HasValue
                && (isSourceOverride || !_physicalSlotBridge && _m.ExistentialCallable != ExistentialCallableRole.Forwarder
                    && _m.SignatureOverrideDeclarations.OrEmpty().Contains(edge.DeclarationId.Value, StringComparer.Ordinal))).ToArray();
            if (selected.Length != 0)
            {
                method.SignatureOverrideDeclarations = selected
                    .Select(edge => edge.PhysicalDeclarationId.OrDefault() ?? edge.DeclarationId.Value)
                    .Distinct(StringComparer.Ordinal).ToArray();
                if (coldEntry)
                    method.OverrideRepresentationDeclarations = selected
                        .Select(edge => (Slot: edge.PhysicalDeclarationId.Value, Source: edge.DeclarationId.Value))
                        .Distinct().ToDictionary(edge => edge.Slot, edge => edge.Source);
            }
        }

        void CarrySourceDeclaration(BirFunctionDeclaration method)
        {
            if (method.TypeParams.HasValue)
                OwnerConstrainedMethodLowering.PreserveDispatchBounds(method, method.TypeParams.Value);
            method.KotlinSourceMember = _m.KotlinSourceMember.HasValue ? _m.KotlinSourceMember : _name;
            method.SuspendSourceParams = _params.Select(parameter => BirGraphValue.CopyType(parameter.DeclarationType)).ToArray();
            method.SuspendSourceRet = _m.Ret.HasValue ? OptionalField<TypeNode>.Of(BirGraphValue.CopyType(_m.Ret.Value)) : OptionalField<TypeNode>.Null;
        }

        void CarryKotlinDeclarationMetadata(BirFunctionDeclaration method)
        {
            method.VersionOverload = _m.VersionOverload;
            method.FacadeModalityFlags = _m.FacadeModalityFlags;
            if (_m.NullableRepresentationFrame.IsPresent) method.NullableRepresentationFrame = _m.NullableRepresentationFrame;
            CallableVisibilityLowering.Copy(_m, method);
            RoundtripMetadata.CopySourceOverloadPriority(_m, method);
            var source = _m.Mods.OrDefault();
            if (source?.Operator.OrDefault() == true || source?.Infix.OrDefault() == true || source?.Inline.OrDefault() == true)
            {
                var modifiers = method.Mods.OrDefault() ?? new BirModifiers();
                if (source.Operator.OrDefault()) modifiers.Operator = true;
                if (source.Infix.OrDefault()) modifiers.Infix = true;
                if (source.Inline.OrDefault()) modifiers.Inline = true;
                method.Mods = modifiers;
            }
            if (_m.InlineBir.IsPresent) method.InlineBir = _m.InlineBir.HasValue
                ? OptionalField<byte[]>.Of(_m.InlineBir.Value.ToArray()) : _m.InlineBir;
            if (_m.MethodTypeParameterBoundsPre.IsPresent) method.MethodTypeParameterBoundsPre = _m.MethodTypeParameterBoundsPre;
            if (_m.SemanticReifiedIndices.IsPresent) method.SemanticReifiedIndices = _m.SemanticReifiedIndices.HasValue
                ? OptionalField<int[]>.Of(_m.SemanticReifiedIndices.Value.ToArray()) : _m.SemanticReifiedIndices;
            if (_m.NullableWitnessIndices.IsPresent) method.NullableWitnessIndices = _m.NullableWitnessIndices.HasValue
                ? OptionalField<int[]>.Of(_m.NullableWitnessIndices.Value.ToArray()) : _m.NullableWitnessIndices;
            if (_m.ReflectedWitnessIndices.HasValue) method.ReflectedWitnessIndices = _m.ReflectedWitnessIndices.Value.ToArray();
            RoundtripMetadata.CopySourceMethodIdentity(_m, method);
        }

        string ForwarderEntry(bool cold) =>
            _m.ExistentialCallable == ExistentialCallableRole.Forwarder && _typeParams.Count != 0 &&
            _selfType is TypeNode.Fqn owner && _m.SignatureOverrideDeclarations.OrEmpty() is { Length: > 0 } slots
                ? DeclarationIdentityBinding.InheritedProjectionId(owner.Name, slots) + (cold ? "|cold" : "") : null;

        void CarryPhysicalSlotFacts(BirFunctionDeclaration method, bool coldEntry)
        {
            method.ExistentialCallable = _m.ExistentialCallable;
            if (coldEntry && (_declarationId ?? _m.RoundtripDeclarationIdentity.OrDefault()?.DeclarationId.OrDefault()) is { } task)
                RuntimeMethodDefinitions.IdentityOf(method).GeneratedFrom = (MethodRole.Continuation, task);
            // A published synthetic MethodDef has no source ID to copy. Its
            // two physical entries still belong to the same selected slot.
            if (_declarationId == null && _m.RoundtripDeclarationIdentity.OrDefault()?.DeclarationId.OrDefault() is { } published)
                RoundtripMetadata.PublishPhysicalMethodDefinition(method, coldEntry ? published + "|cold" : published);
            if (_m.MaterialFrameOrigin is { } origin) method.MaterialFrameOrigin = coldEntry ? origin + "|cold" : origin;
            // Both direct implementations and forwarding methods can implement
            // selected local slots absent from the FIR override list. Project those
            // links as well, retaining imported entries selected by CarryOverrideMarkers.
            if (_m.SignatureOverrideDeclarations.HasValue)
            {
                var physical = _m.SignatureOverrideDeclarations.Value.AsEnumerable();
                if (_m.ExistentialCallable != ExistentialCallableRole.Forwarder)
                    physical = physical.Except(_overrideMarkers.Select(edge => edge.DeclarationId.OrDefault()), StringComparer.Ordinal);
                var overrides = method.SignatureOverrideDeclarations.OrEmpty()
                    .Union(physical.Select(id => coldEntry ? id + "|cold" : id), StringComparer.Ordinal).ToArray();
                if (overrides.Length != 0) method.SignatureOverrideDeclarations = overrides;
            }
            if (ForwarderEntry(coldEntry) is { } entry) method.LocalBodyEntry = new(entry, null);
            if (_m.ImplicitExistentialImplementationId is string implementation)
                method.ImplicitExistentialImplementationId = coldEntry ? implementation + "|cold" : implementation;
            if (!_physicalSlotBridge) return;
            method.PhysicalSlotBridge = true;
            method.OverrideAdapterGroup = _m.OverrideAdapterGroup;
            if (_clrInterfaceSlotBridge) method.ClrInterfaceSlotBridge = true;
            // A hot-only adapter fills the Task slot; binding its cold entry
            // to the same override would redispatch the adapter to itself.
            if (coldEntry && _taskOnlySlotBridge) return;
            if (_taskOnlySlotBridge) method.SuspendTaskOnlyBridge = true;
            if (Project(_clrInterfaceImpls) is { } interfaces) method.ClrInterfaceImpls = interfaces;
            if (Project(_clrBaseImpls) is { } bases) method.ClrBaseImpls = bases;

            BirMethodImpl[] Project(OptionalField<BirMethodImpl[]> source)
            {
                if (!source.HasValue || source.Value.Length == 0) return null;
                var descriptors = source.Value.Select(item => (BirMethodImpl)_module.Transitions.CloneIndependent(item)).ToArray();
                foreach (var descriptor in descriptors)
                {
                    if (coldEntry)
                    {
                        if (descriptor.LocalOverrideTarget is { } target)
                            descriptor.LocalOverrideTarget = target + "|cold";
                        if (descriptor.LocalMethodDefinition is { } selected)
                            descriptor.LocalMethodDefinition = _module.ColdDefinitionOf(selected);
                        if (descriptor.SelectedReferenceMethod is { } taskSlot)
                        {
                            // This is a different MethodDef in the same selected
                            // declaration family, not a renamed Task entry.
                            var coldSlot = _module.References.PublishedColdEntry(taskSlot);
                            descriptor.SelectedReferenceMethod = coldSlot;
                            descriptor.Member = coldSlot.Name;
                            descriptor.MemberRef = default; // A frozen Task operand cannot select the cold entry.
                            UsePhysicalSignature(descriptor, coldSlot);
                        }
                        else
                        {
                            descriptor.Member = (descriptor.Member.OrDefault() ?? _name) + "$dotkt_suspend";
                            descriptor.Params = descriptor.Params.OrEmpty().Append(ContAny()).ToArray();
                            descriptor.Ret = AnyTn;
                        }
                    }
                    else if (descriptor.SelectedReferenceMethod is { } taskSlot)
                        UsePhysicalSignature(descriptor, taskSlot);
                    else if (_m.ExistentialCallable == ExistentialCallableRole.Forwarder)
                    {
                        // The generated forwarder implements its paired carrier slot
                        // with the very same completion ABI, including Task for Unit.
                        descriptor.Ret = BirGraphValue.CopyType(method.Ret.Value);
                    }
                    else if (descriptor.Ret.HasValue)
                    {
                        var result = descriptor.Ret.Value;
                        descriptor.Ret = IsUnitTn(result) && !descriptor.DotktValueReturn.OrDefault()
                            ? CoreTaskType(_refs)
                            : CoreTaskType(_refs, BirTypeLowering.AsReadonlyResultSlot(result, _refs));
                    }
                    descriptor.DotktValueReturn = default;
                }
                return descriptors;

                void UsePhysicalSignature(BirMethodImpl descriptor, System.Reflection.MethodInfo selected)
                {
                    var emitted = _module.References.EmittedMethodOf(selected);
                    var signature = _module.References.LinkMethodSignature(emitted, required: true);
                    var arguments = ((TypeNode.Fqn)descriptor.Owner.Value).Args ?? [];
                    descriptor.Member = emitted.Name;
                    descriptor.Params = signature.Parameters.Select(type => SupertypeGraph.SubstOwnerTvs(type, arguments)).ToArray();
                    descriptor.Ret = SupertypeGraph.SubstOwnerTvs(signature.Return, arguments);
                }
            }
        }
    }
}
