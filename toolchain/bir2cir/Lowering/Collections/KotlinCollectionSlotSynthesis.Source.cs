using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using ForwardingTarget = KotlinOverrideSlotBridge.ForwardingTarget;
using SelectedMethodHeader = KotlinOverrideSlotBridge.SelectedMethodHeader;
using SelectedParameterHeader = KotlinOverrideSlotBridge.SelectedParameterHeader;

static partial class KotlinCollectionSlotSynthesis
{
    sealed class SourceDefinition(IBirTypeDeclaration declaration)
    {
        internal IBirTypeDeclaration Declaration => declaration;
        internal string Name => declaration.Name.OrDefault();
        internal string Kind => declaration.Kind.OrDefault();
        internal int Arity => TypeParameterFrame.Count(declaration);
        internal TypeNode.Fqn Base => declaration.Base.OrDefault() as TypeNode.Fqn;
        internal IEnumerable<TypeNode.Fqn> Interfaces => declaration.Interfaces.OrEmpty().OfType<TypeNode.Fqn>();
        internal BirFunctionDeclaration[] Methods => declaration.Methods.OrEmpty();
        // The physical self frame includes the captured outer prefix, not only own parameters.
        internal TypeNode[] OwnArguments => Enumerable.Range(0, Arity).Select(index => (TypeNode)new TypeNode.Tv("type", index)).ToArray();
    }

    sealed record SourceTarget(ForwardingTarget Forward, SelectedMethodHeader Method, bool Closed,
        IReadOnlyList<BirOverride> Overrides, TypeNode[] DeclarationSignature = null, TypeNode[] QueryBounds = null)
    {
        internal static SourceTarget Local(TypeNode.Fqn owner, BirFunctionDeclaration method) =>
            new(ForwardingTarget.Local(owner, method, method.ExplicitClrName.OrDefault() ?? method.Name.Value),
                SelectedMethodHeader.FromSource(method), false, method.Overrides.OrEmpty());
    }

    internal static void ApplyAll(IReadOnlyList<BirFileDeclaration> roots, ReferenceMetadataIndex refs, ValueTypeOracle isValue,
        ValueRepresentationLowering values,
        Action<IBirTypeDeclaration, IReadOnlyList<BirFunctionDeclaration>> onAppended = null,
        AliasDeclarationTransitions aliases = null)
    {
        var inherited = KotlinOverrideSlotBridge.SelectedInheritedCollectionMethods(roots, refs, isValue, aliases);
        var definitions = new Dictionary<string, SourceDefinition>(StringComparer.Ordinal);
        foreach (var declaration in roots.SelectMany(root => root.Types.OrEmpty()))
            if (declaration.Name.HasValue) definitions[declaration.Name.Value] = new(declaration);
        var visited = new HashSet<SourceDefinition>();
        foreach (var owner in definitions.Values.Where(owner => owner.Kind is "class" or "interface").ToArray()) Visit(owner);

        void Visit(SourceDefinition owner)
        {
            if (!visited.Add(owner)) return;
            var bases = LocalSourceBases(owner, definitions).ToArray();
            // Consult the exact inherited MethodImpls even if the original file
            // order placed a derived declaration before its base.
            foreach (var parent in bases.Reverse()) Visit(parent);
            if (!owner.Declaration.Methods.HasValue) return;
            var bridges = new List<BirFunctionDeclaration>();
            var interfaces = new HashSet<TypeNode.Fqn>();
            var candidates = inherited.GetValueOrDefault(owner.Name)?.Select(candidate => new SourceTarget(candidate.Target,
                candidate.Method, true, candidate.Overrides, candidate.DeclarationSignature, candidate.QueryBounds)).ToArray();
            foreach (var slot in Slots)
            {
                var own = DeclaresSourceConcretely(owner, slot, refs);
                if (!TryResolveSourceImplementation(owner, slot, definitions, candidates, refs, out var target, own)) continue;
                var selected = refs.CompilerRuntimeInstanceSlot(slot.SlotInterface, slot.SlotMember, slot.Arity);
                var contract = selected.Owner;
                var selection = selected.Bind(new BirMethodImpl());
                MethodDefinitionIdentity LocalSlot(string key) =>
                    definitions.TryGetLocalOwner(contract, out var definition)
                        ? definition.Methods.SingleOrDefault(m => m.DeclarationId.OrDefault() == key)?.LocalMethodDefinition : null;
                bool Implements(BirFunctionDeclaration method) =>
                    method.ClrInterfaceImpls.OrEmpty().Any(implementation =>
                        implementation.Owner.OrDefault() is TypeNode.Fqn actual
                        && refs.SameCarrierDefinition(contract, actual)
                        && ClrMemberResolution.SameSelectedMethodImplDeclaration(selection, implementation, refs, LocalSlot));
                if (owner.Methods.Concat(bridges).Any(Implements)
                    || own == null && bases.Any(parent => parent.Methods.Any(Implements))) continue;
                var bridge = SourceBridge(owner, slot, target, definitions, selected, refs, values);
                bridges.Add(bridge);
                interfaces.Add(contract);
            }
            if (bridges.Count == 0) return;
            var currentInterfaces = owner.Declaration.Interfaces.OrEmpty().ToList();
            foreach (var contract in interfaces)
                if (!currentInterfaces.OfType<TypeNode.Fqn>().Any(type => refs.SameCarrierDefinition(contract, type)))
                    currentInterfaces.Add(contract);
            owner.Declaration.Interfaces = currentInterfaces.ToArray();
            owner.Declaration.Methods = owner.Methods.Concat(bridges).ToArray();
            onAppended?.Invoke(owner.Declaration, bridges);
        }
    }

    static BirFunctionDeclaration DeclaresSourceConcretely(SourceDefinition owner, Slot slot, ReferenceMetadataIndex refs)
    {
        var matches = owner.Methods.Where(method => !method.Static.OrDefault() && !method.PhysicalSlotBridge.OrDefault()
            && (!method.Abstract.OrDefault() || slot.SourceRead)
            && refs.CollectionProtocols.Reached(method.Overrides.OrEmpty()).Any(edge => edge.Role == slot)).ToArray();
        if (matches.Length > 1)
            throw new InvalidOperationException($"bir2cir: '{owner.Name}' has {matches.Length} source declarations overriding "
                + $"'{slot.DeclaringInterface}.{slot.Member}' — the Kotlin slot to implement is ambiguous. That is a "
                + "frontend-fact defect, not something to resolve by picking one.");
        return matches.SingleOrDefault();
    }

    static IEnumerable<SourceDefinition> LocalSourceBases(SourceDefinition owner, IReadOnlyDictionary<string, SourceDefinition> definitions)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { owner.Name };
        for (var application = owner.Base; application != null && seen.Add(application.Name);)
        {
            if (!definitions.TryGetLocalOwner(application, out var parent)) break;
            yield return parent;
            application = parent.Base;
        }
    }

    static bool TryResolveSourceImplementation(SourceDefinition owner, Slot slot,
        IReadOnlyDictionary<string, SourceDefinition> definitions, IReadOnlyList<SourceTarget> selected,
        ReferenceMetadataIndex refs, out SourceTarget target, BirFunctionDeclaration own)
    {
        if (own != null)
        {
            target = SourceTarget.Local(new TypeNode.Fqn(owner.Name, owner.Arity == 0 ? null : owner.OwnArguments), own);
            return true;
        }
        var candidates = selected?.Where(candidate =>
        {
            var roles = refs.CollectionProtocols.Reached(candidate.Overrides).Select(edge => edge.Role).ToArray();
            return (slot.SourceRead || roles.Any(IsSupplemental)) && roles.Contains(slot);
        }).ToArray();
        if (candidates is { Length: 1 }) { target = candidates[0]; return true; }
        if (candidates is { Length: > 1 })
            throw new InvalidOperationException($"bir2cir: '{owner.Name}' carries multiple implementations selected for '{slot.DeclaringInterface}.{slot.Member}'");
        // External defaults carry their own slot interfaces; only current local declarations are searched here.
        foreach (var (application, definition) in LocalSourceSupertypeClosure(owner, definitions))
            if (DeclaresSourceConcretely(definition, slot, refs) is { } method)
            {
                target = SourceTarget.Local(application, method);
                return true;
            }
        target = null;
        return false;
    }

    static IEnumerable<(TypeNode.Fqn, SourceDefinition)> LocalSourceSupertypeClosure(SourceDefinition owner,
        IReadOnlyDictionary<string, SourceDefinition> definitions)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { owner.Name };
        var pending = new Queue<TypeNode.Fqn>();
        void Enqueue(SourceDefinition from, TypeNode[] arguments)
        {
            if (from.Base != null) pending.Enqueue((TypeNode.Fqn)Subst(from.Base, arguments));
            foreach (var iface in from.Interfaces) pending.Enqueue((TypeNode.Fqn)Subst(iface, arguments));
        }
        Enqueue(owner, owner.OwnArguments);
        while (pending.TryDequeue(out var application))
        {
            if (!definitions.TryGetLocalOwner(application, out var definition) || !seen.Add(application.Name)) continue;
            yield return (application, definition);
            var arguments = application.Args ?? Array.Empty<TypeNode>();
            if (arguments.Length == definition.Arity) Enqueue(definition, arguments);
        }
    }

    static ErasedElementValues.BoundDeclaration SourceMethodBounds(SelectedMethodHeader method) => new(
        method.NullableRepresentationFrame.OrDefault(), method.TypeParams.OrEmpty().Select(parameter => parameter.Constraints.OrEmpty()).ToArray(),
        method.MethodTypeParameterBoundsPre.OrDefault()?.Bounds);

    static ErasedElementValues.BoundDeclaration SourceOwnerBounds(SourceDefinition owner)
    {
        var facts = NullableRepresentationViews.TypeFacts((BirGraphValue)owner.Declaration);
        return new(facts?.NullableFrame, TypeParameterFrame.Declarations(owner.Declaration)
            .Select(parameter => parameter.Constraints.OrEmpty()).ToArray(), facts?.Bounds);
    }

    static BirFunctionDeclaration SourceBridge(SourceDefinition owner, Slot slot, SourceTarget target,
        IReadOnlyDictionary<string, SourceDefinition> definitions, ReferenceMetadataIndex.RuntimeInstanceSlot selected,
        ReferenceMetadataIndex refs, ValueRepresentationLowering values)
    {
        var parameters = target.Method.Params.OrEmpty();
        var declared = parameters.Select(parameter => parameter.Type.OrDefault()).ToArray();
        if (declared.Length != slot.Arity || declared.Any(type => type == null)
            || slot.Arity != 0 && slot.Parameters.Length != slot.Arity)
            throw new InvalidOperationException($"bir2cir: the declaration implementing '{slot.DeclaringInterface}.{slot.Member}' on '{owner.Name}' has "
                + $"{declared.Length} readable parameter(s), but the slot declares {slot.Arity} parameter(s) and {slot.Parameters.Length} carrier fact(s).");
        var arguments = target.Forward.Owner.Args ?? Array.Empty<TypeNode>();
        TypeNode InCaller(TypeNode type) => target.Closed ? type : Subst(type, arguments);
        TypeNode QueryGuard(int index)
        {
            var parameter = parameters[index];
            if (!target.Closed && UsesErasedQueryCarrier(declared[index])
                && definitions.TryGetLocalOwner(target.Forward.Owner, out var definition)
                && (parameter.KotlinType.OrDefault() ?? parameter.NullableGeneric.OrDefault()) is { } semantic
                && GenericQueryBound(semantic, SourceMethodBounds(target.Method), SourceOwnerBounds(definition),
                    type => type is TypeNode.Fqn named && (definitions.TryGetLocalOwner(named, out var local)
                        ? local.Kind == "interface" : refs?.IsInterfaceType(named) == true), refs?.Vocabulary.NullableFrames) is { } bound)
                return InCaller(bound);
            return InCaller(QueryGuardType(declared[index], target.QueryBounds?.ElementAtOrDefault(index), parameter.NullableFlags.OrDefault()));
        }
        var bridgeParameters = new List<BirParameter>();
        var signature = new List<TypeNode>();
        var callSignature = new List<TypeNode>();
        var callArguments = new List<IBirExpression>();
        for (var index = 0; index < declared.Length; index++)
        {
            var physical = InCaller(declared[index]);
            var carrier = slot.Parameters[index];
            var name = "p" + index;
            var optionalAny = new TypeNode.Nullable(new TypeNode.Fqn("kotlin.Any"));
            var remapping = new TypeNode.Fn(false, optionalAny, new TypeNode[] { optionalAny, optionalAny });
            var slotType = carrier == ParameterCarrier.MapRemapping ? remapping
                : carrier != ParameterCarrier.Exact ? (TypeNode)new TypeNode.Fqn("kotlin.Any") : physical;
            var parameter = new BirParameter { Name = name, Type = BirGraphValue.CopyType(slotType) };
            if (carrier == ParameterCarrier.MapRemapping) parameter.FunctionSignatureType = BirGraphValue.CopyType(remapping);
            bridgeParameters.Add(parameter);
            signature.Add(carrier == ParameterCarrier.MapRemapping
                ? new TypeNode.Mod(false, FunctionSignatureIdentity.DeclarationType(remapping), BirGraphValue.CopyType(remapping))
                : BirGraphValue.CopyType(slotType));
            callSignature.Add(BirGraphValue.CopyType(physical));
            callArguments.Add(carrier switch {
                ParameterCarrier.Exact => SourceLocal(parameter),
                ParameterCarrier.ErasedValue or ParameterCarrier.ErasedInput or ParameterCarrier.MapRemapping
                    => new BirCast { Type = BirGraphValue.CopyType(physical), E = SourceLocal(parameter),
                        _exactBridgeCast = true, _physicalDeclarationSignature = true },
                ParameterCarrier.ErasedCollection => SourceCollectionArgument(slot, parameters[index], physical, parameter),
                _ => throw new InvalidOperationException($"bir2cir: unknown collection slot carrier {carrier}"),
            });
        }
        var contract = selected.Owner;
        var targetReturn = InCaller(target.Method.Ret.OrDefault() ?? new TypeNode.Fqn("kotlin.Boolean"));
        var slotReturn = slot.EraseReturn ? slot.NullableReturn
            ? new TypeNode.Nullable(new TypeNode.Fqn("kotlin.Any")) : (TypeNode)new TypeNode.Fqn("kotlin.Any")
            : selected.Signature(definitions.GetValueOrDefault(contract.Name)?.Methods ?? [], refs).Return
                ?? throw new InvalidOperationException($"Missing result for collection slot '{slot.SlotInterface}.{slot.SlotMember}'");
        var call = target.Forward.Call(callSignature.ToArray(), callArguments.ToArray(), BirGraphValue.CopyType(targetReturn), true);
        if (target.Method.RetKotlinType.OrDefault() is { } semanticReturn && NodeType.IsNothing(semanticReturn))
            call.Sty = BirGraphValue.CopyType(semanticReturn);
        if (target.Closed)
        {
            call.DynRet = BirGraphValue.CopyType(targetReturn);
            call.CalleeParams = target.DeclarationSignature == null ? OptionalField<TypeNode[]>.Null
                : OptionalField<TypeNode[]>.Of(target.DeclarationSignature.Select(BirGraphValue.CopyType).ToArray());
        }
        if (slot.Kind == "getter" && (!target.Closed || target.Method.ExplicitClrName.OrDefault() == target.Method.Name.OrDefault()))
        {
            if (!target.Method.Property(out var property, out var accessor))
                throw new InvalidOperationException("Map getter bridge has no declaration-owned property identity");
            call.Method = property; call.Prop = accessor;
            KotlinPropertyAccessors.PreserveCallIdentity(call, property, accessor);
        }
        IBirExpression forwarded = slot.EraseReturn ? new BirCast { Type = BirGraphValue.CopyType(slotReturn), E = call } : call;
        // Query barriers must run before the argument cast; incompatible erased values return the member's miss value.
        for (var index = declared.Length - 1; index >= 0; index--)
            if (slot.Parameters[index] == ParameterCarrier.ErasedValue)
                forwarded = new BirConditional { Type = BirGraphValue.CopyType(slotReturn),
                    Cond = SourceErasedValueCompatible(QueryGuard(index), bridgeParameters[index], refs),
                    Then = OptionalField<IBirExpression>.Of(forwarded), Else = OptionalField<IBirExpression>.Of(SourceErasedQueryMiss(slot, bridgeParameters)) };
        // One implementation per owner and protocol slot. Leave its spelling
        // movable until the allocator knows the inherited CLR names too.
        var bridge = new BirFunctionDeclaration { Name = slot.Bridge, Static = false, Override = false, Virtual = true,
            DeclarationId = DeclarationIdentityBinding.PhysicalOnlyId(owner.Name,
                $"collection-slot:{slot.SlotInterface}:{slot.SlotMember}:{slot.Arity}"),
            Abstract = false, Vis = "private", Generated = true, GeneratedNameCanMove = true, Params = bridgeParameters.ToArray(),
            Ret = BirGraphValue.CopyType(slotReturn), Body = new IBirStatement[] { new BirReturn { Value = OptionalField<IBirExpression>.Of(forwarded) } },
            Attrs = Array.Empty<BirAttribute>(), PhysicalSlotBridge = true,
            ClrInterfaceImpls = new[] { selected.Bind(new BirMethodImpl { Member = slot.SlotMember,
                Arity = 0, Params = signature.ToArray(), Ret = BirGraphValue.CopyType(slotReturn) }) } };
        if (owner.Kind == "interface") bridge.ClrInterfaceSlotBridge = true;
        // Match the detached old boundary: no class lexical frame or whole-file
        // replay. The generated method's own frame is the complete input here.
        values?.BindMaterializedOperations(bridge);
        return MaterializedExecutable.NormalizeSource(bridge);
    }

    static BirLocal SourceLocal(BirParameter parameter) => new() { Binding = parameter.Binding };
    static BirConstant SourceBool(bool value) => new() { Type = new TypeNode.Fqn("kotlin.Boolean"), Value = new BirLiteral.BooleanLiteral(value) };
    static BirConstant SourceNull() => new() { Type = new TypeNode.Nullable(new TypeNode.Fqn("kotlin.Any")), Value = new BirLiteral.NullLiteral() };

    static BirConditional SourceErasedValueCompatible(TypeNode declared, BirParameter parameter, ReferenceMetadataIndex refs) => new() {
        Type = new TypeNode.Fqn("kotlin.Boolean"), Cond = new BirBinaryOperation { Op = "===", Lhs = SourceLocal(parameter), Rhs = SourceNull() },
        Then = OptionalField<IBirExpression>.Of(SourceNullFits(declared, refs)), Else = new BirIsInstance { Type = BirGraphValue.CopyType(declared), E = SourceLocal(parameter) },
    };

    static IBirExpression SourceNullFits(TypeNode declared, ReferenceMetadataIndex refs) => declared switch {
        TypeNode.Nullable or TypeNode.Oblivious => SourceBool(true),
        TypeNode.Projection projection => SourceNullFits(projection.Of, refs),
        TypeNode.Tv => ForeignStarProjectionBinding.SourceCall("starProjectionTypeAcceptsNull", [refs.PlatformTypeNode("System.Type")],
            new TypeNode.Fqn("kotlin.Boolean"), new BirClassReference { Type = BirGraphValue.CopyType(declared) }),
        _ => SourceBool(false),
    };

    static IBirExpression SourceErasedQueryMiss(Slot slot, IReadOnlyList<BirParameter> parameters) => slot.SlotMember switch {
        "dotktContains" or "dotktMapContainsKey" or "dotktMapContainsValue" or "dotktMapRemoveEntry" or "dotktMapReplaceEntry" => SourceBool(false),
        "dotktMapGet" or "dotktMapRemove" or "dotktMapReplace" => SourceNull(),
        "dotktMapGetOrDefault" => SourceLocal(parameters[1]),
        "dotktIndexOf" or "dotktLastIndexOf" => new BirConstant { Type = new TypeNode.Fqn("kotlin.Int"), Value = new BirLiteral.IntegerLiteral(-1) },
        _ => throw new InvalidOperationException($"bir2cir: erased-value slot '{slot.SlotInterface}.{slot.SlotMember}' has no query-miss value"),
    };

    static BirLocal SourceCollectionArgument(Slot slot, SelectedParameterHeader parameter, TypeNode declared, BirParameter input)
    {
        ValidateCollectionArgument(slot, parameter.KotlinType.OrDefault() ?? parameter.NullableGeneric.OrDefault() ?? parameter.Type.OrDefault(), declared);
        return SourceLocal(input);
    }
}
