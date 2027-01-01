using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class InheritedClassInterfaceBridge
{
    // These are THIS phase's physical declarations, not the original source
    // inventory. Methods remain live as forwarders are appended to an owner.
    sealed class SourceDefinition(IBirTypeDeclaration declaration, Func<TypeNode, TypeNode, bool> selectedInterfaceProjection)
    {
        internal IBirTypeDeclaration Declaration => declaration;
        internal Func<TypeNode, TypeNode, bool> SelectedInterfaceProjection { get; } = selectedInterfaceProjection;
        internal string Name => declaration.Name.OrDefault();
        internal string Kind => declaration.Kind.OrDefault();
        // Match this owner's late collector, not the earlier hierarchy's
        // captured + own source frame. FBound already supplied the live vector.
        internal int Arity => declaration.TypeParams.OrEmpty().Length;
        internal TypeNode.Fqn Base => declaration.Base.OrDefault() as TypeNode.Fqn;
        internal IEnumerable<TypeNode.Fqn> Interfaces => declaration.Interfaces.OrEmpty().OfType<TypeNode.Fqn>();
        internal BirFunctionDeclaration[] Methods => declaration.Methods.OrEmpty();
        internal TypeNode[] OwnArguments => Enumerable.Range(0, Arity).Select(index => (TypeNode)new TypeNode.Tv("type", index)).ToArray();
    }

    readonly record struct SourceMethodMatch(TypeNode.Fqn ConstructedOwner, BirFunctionDeclaration Method);

    internal static void ApplyAll(IReadOnlyList<BirFileDeclaration> roots,
        Action<IBirTypeDeclaration, IReadOnlyList<BirFunctionDeclaration>> onAppended = null,
        Func<string, Func<TypeNode, TypeNode, bool>> localInterfaceProjection = null)
    {
        var definitions = new Dictionary<string, SourceDefinition>(StringComparer.Ordinal);
        foreach (var declaration in roots.SelectMany(root => root.Types.OrEmpty()))
            if (declaration.Name.OrDefault() is { } name)
                definitions[name] = new SourceDefinition(declaration, localInterfaceProjection?.Invoke(name));
        var classes = definitions.Values.Where(definition => definition.Kind == "class").ToArray();
        // Finish every owned slot first. A derived class must not observe an
        // inherited nonvirtual method which will become virtual in this pass.
        foreach (var owner in classes) NormalizeOwnedSourceSlots(owner, definitions);
        foreach (var owner in classes)
        {
            var appended = AddSourceBridges(owner, definitions);
            if (appended.Count != 0) onAppended?.Invoke(owner.Declaration, appended);
        }
    }

    static IEnumerable<(TypeNode.Fqn Application, SourceDefinition Definition, TypeNode[] Arguments)> ReachableSourceInterfaces(SourceDefinition owner,
        IReadOnlyDictionary<string, SourceDefinition> definitions)
    {
        var pending = new Queue<TypeNode.Fqn>(owner.Interfaces);
        var seen = new HashSet<TypeNode.Fqn>();
        while (pending.TryDequeue(out var application))
        {
            if (application.DeclarationAssembly != null || !seen.Add(application)
                || !definitions.TryGetValue(application.Name, out var definition) || definition.Kind != "interface") continue;
            var arguments = EffectiveArgs(application, definition.Arity);
            if (arguments == null) continue;
            yield return (application, definition, arguments);
            foreach (var parent in definition.Interfaces)
                pending.Enqueue((TypeNode.Fqn)SupertypeGraph.SubstOwnerTvs(parent, arguments));
        }
    }

    static bool MatchesSourceSignature(BirFunctionDeclaration method, int arity, TypeNode[] parameters, TypeNode result,
        TypeNode[] ownerArguments, TypeNode[] signature)
        => method.TypeParams.OrEmpty().Length == arity && method.Params.HasValue && method.Params.Value.Length == parameters.Length
            && method.Params.Value.Select((parameter, index) =>
                SupertypeGraph.SubstOwnerTvs(parameter.Type.OrDefault(), ownerArguments) == parameters[index]
                && (signature == null || SupertypeGraph.SubstOwnerTvs(FunctionSignatureIdentity.SignatureType(parameter), ownerArguments) == signature[index]))
                .All(matches => matches)
            && SupertypeGraph.SubstOwnerTvs(method.Ret.OrDefault(), ownerArguments) == result;

    static bool OwnsSelectedSlot(BirFunctionDeclaration method, BirFunctionDeclaration slot, TypeNode.Fqn application,
        Func<TypeNode, TypeNode, bool> selectedInterfaceProjection)
    {
        if (slot.DeclarationId.OrDefault() is not string identity || application.DeclarationAssembly != null
            || method.Static.OrDefault()) return false;
        if (method.ClrInterfaceImpls.OrEmpty().Any(edge => edge.LocalOverrideTarget == identity
                && SupertypeGraph.SameLocalApplication(edge.Owner.OrDefault(), application))) return true;
        if (method.Vis.OrDefault() is not (null or "public")) return false;
        // Carrier synthesis records the exact physical slot on its implicit
        // implementer. A bare declaration ID suffices only without a TypeSpec.
        if (application.Args is not { Length: > 0 }
            && method.SignatureOverrideDeclarations.OrEmpty().Contains(identity)) return true;
        return method.Overrides.OrEmpty().Any(edge =>
            SupertypeGraph.SelectsLocalMethodSlot(edge, identity, application, selectedInterfaceProjection));
    }

    static void NormalizeOwnedSourceSlots(SourceDefinition owner, IReadOnlyDictionary<string, SourceDefinition> definitions)
    {
        if (!owner.Declaration.Methods.HasValue) return;
        foreach (var (application, iface, arguments) in ReachableSourceInterfaces(owner, definitions))
        {
            foreach (var slot in iface.Methods)
            {
                if (slot.Static.OrDefault() || !slot.Abstract.OrDefault() || !slot.Name.HasValue || !slot.Params.HasValue) continue;
                var parameters = slot.Params.Value.Select(parameter => SupertypeGraph.SubstOwnerTvs(parameter.Type.OrDefault(), arguments)).ToArray();
                var result = SupertypeGraph.SubstOwnerTvs(slot.Ret.OrDefault(), arguments);
                if (parameters.Any(type => type == null) || result == null) continue;
                var signature = slot.Params.Value.Select(parameter => SupertypeGraph.SubstOwnerTvs(FunctionSignatureIdentity.SignatureType(parameter), arguments)).ToArray();
                var selected = owner.Methods.Where(method => OwnsSelectedSlot(method, slot, application,
                    owner.SelectedInterfaceProjection)).ToArray();
                if (selected.Length != 1 || !MatchesSourceSignature(selected[0], slot.TypeParams.OrEmpty().Length,
                        parameters, result, owner.OwnArguments, signature)) continue;
                var method = selected[0];
                // An exact carrier implementation needs a virtual MethodDef, but
                // an originally nonvirtual Kotlin method does not gain an override point.
                if (slot.ExistentialCallable == ExistentialCallableRole.Slot && !method.Virtual.OrDefault()
                    && !method.SourceCallableVirtual && !method.Override.OrDefault() && !method.Abstract.OrDefault())
                    method.ClrFinal = true;
                method.Virtual = true;
            }
        }
    }

    static IReadOnlyList<BirFunctionDeclaration> AddSourceBridges(SourceDefinition owner,
        IReadOnlyDictionary<string, SourceDefinition> definitions)
    {
        if (!owner.Declaration.Methods.HasValue) owner.Declaration.Methods = Array.Empty<BirFunctionDeclaration>();
        var appended = new List<BirFunctionDeclaration>();
        var forwarders = new Dictionary<string, BirFunctionDeclaration>(StringComparer.Ordinal);
        foreach (var (application, iface, arguments) in ReachableSourceInterfaces(owner, definitions))
        {
            foreach (var slot in iface.Methods.ToArray())
            {
                if (slot.Static.OrDefault() || !slot.Abstract.OrDefault() || !slot.Name.HasValue || !slot.Params.HasValue) continue;
                var parameters = slot.Params.Value.Select(parameter => SupertypeGraph.SubstOwnerTvs(parameter.Type.OrDefault(), arguments)).ToArray();
                var result = SupertypeGraph.SubstOwnerTvs(slot.Ret.OrDefault(), arguments);
                if (parameters.Any(type => type == null) || result == null) continue;
                // This bridge copies the value types. The final slot bridge
                // owns any distinct CLR signature (including modifiers).
                if (!slot.Params.Value.Select(parameter => SupertypeGraph.SubstOwnerTvs(
                        FunctionSignatureIdentity.SignatureType(parameter), arguments)).SequenceEqual(parameters)) continue;
                if (owner.Methods.Any(method => OwnsSelectedSlot(method, slot, application, owner.SelectedInterfaceProjection))
                    || owner.Declaration is BirClassDefinition concrete && concrete.Abstract.OrDefault()) continue;
                var target = FindSelectedSourceBaseMethod(owner, definitions, application,
                    slot.TypeParams.OrEmpty().Length, parameters, result, slot.DeclarationId.OrDefault());
                if (target == null) continue;
                var identity = target.Value.Method.DeclarationId.OrDefault()
                    ?? throw new InvalidOperationException("Selected inherited implementation has no declaration identity");
                // One selected base declaration has one reachable construction
                // in the class chain. Each admitted slot shares its calling
                // signature, but owns a separate closed MethodImpl.
                if (forwarders.TryGetValue(identity, out var forwarder))
                {
                    AttachSelectedSourceSlot(forwarder, application, arguments, slot, parameters.Length, result);
                    continue;
                }
                var bridge = BuildSourceBridge(application, arguments, slot, parameters, result, target.Value);
                forwarders.Add(identity, bridge);
                bridge.DeclarationId = DeclarationIdentityBinding.InheritedProjectionId(owner.Name, new[] { identity });
                if (bridge.MaterialFrameOrigin != null)
                    bridge.LocalBodyEntry = new(bridge.DeclarationId.Value, slot.NullableRepresentationFrame.OrDefault());
                bridge.DeclarationSourceName = bridge.Name;
                bridge.Generated = true;
                owner.Declaration.Methods = owner.Methods.Append(bridge).ToArray();
                appended.Add(bridge);
            }
        }
        return appended;
    }

    static SourceMethodMatch? FindSelectedSourceBaseMethod(SourceDefinition owner,
        IReadOnlyDictionary<string, SourceDefinition> definitions, TypeNode.Fqn application, int arity,
        TypeNode[] parameters, TypeNode result, string slotIdentity)
    {
        if (slotIdentity == null
            || owner.Declaration is not BirClassDefinition { InheritedClassMethods.HasValue: true } declaration) return null;
        // The inherited fact whose override edge names this slot is the one selection; two facts naming one slot, or a
        // selected local implementation without its declaration identity, are malformed rather than "not inherited".
        var selected = declaration.InheritedClassMethods.Value.Where(fact =>
            fact.Overrides.OrEmpty().Any(edge => edge.Kind.OrDefault() == "method"
                && SupertypeGraph.SelectsLocalMethodSlot(edge, slotIdentity, application, owner.SelectedInterfaceProjection))).Take(2).ToArray();
        if (selected.Length > 1)
            throw new InvalidOperationException($"bir2cir: '{owner.Name}' has two inherited implementations of slot '{slotIdentity}'");
        if (selected.Length == 0) return null;
        var fact = selected[0];
        var target = fact.InheritedImplementation.OrDefault()
            ?? throw new InvalidOperationException($"bir2cir: inherited class method fact on '{owner.Name}' has no selected implementation");
        if (!fact.Params.HasValue || fact.Params.Value.Length != parameters.Length || fact.Ret.OrDefault() != result
            || target.TypeParams.OrEmpty().Length != arity
            || target.Owner.OrDefault() is not TypeNode.Fqn { DeclarationAssembly: null } selectedOwner) return null;
        var selectedId = target.DeclarationId.OrDefault()
            ?? throw new InvalidOperationException($"bir2cir: inherited implementation '{selectedOwner.Name}.{target.Member.OrDefault()}' of '{owner.Name}' has no declaration identity");
        var current = owner.Base == null ? null : (TypeNode.Fqn)SupertypeGraph.SubstOwnerTvs(owner.Base, owner.OwnArguments);
        var seen = new HashSet<TypeNode.Fqn>();
        while (current is { DeclarationAssembly: null } && seen.Add(current) && definitions.TryGetValue(current.Name, out var definition))
        {
            var arguments = EffectiveArgs(current, definition.Arity);
            if (arguments == null) return null;
            if (current.Name == selectedOwner.Name)
            {
                var declared = definition.Methods.Where(method => method.DeclarationId.OrDefault() == selectedId).ToArray();
                if (declared.Length != 1)
                    throw new InvalidOperationException($"bir2cir: '{current.Name}' declares {declared.Length} methods with selected identity '{selectedId}'");
                var matches = declared.Where(method => !method.Static.OrDefault() && !method.Abstract.OrDefault()
                    && method.Vis.OrDefault() is null or "public").ToArray();
                if (matches.Length != 1 || matches[0].Virtual.OrDefault() || matches[0].Override.OrDefault()) return null;
                // Validate the selected body for this unadapted forwarder,
                // without trying a different declaration if it needs a bridge.
                if (!MatchesSourceSignature(matches[0], arity, parameters, result, arguments, parameters)
                    || !KotlinOverrideSlotBridge.SameSourceMethodTypeParameterShape(
                        KotlinOverrideSlotBridge.SemanticMethodTypeParameters(matches[0]),
                        KotlinOverrideSlotBridge.SemanticMethodTypeParameters(target), arguments, arguments)) return null;
                return new SourceMethodMatch(current, matches[0]);
            }
            current = definition.Base == null ? null : (TypeNode.Fqn)SupertypeGraph.SubstOwnerTvs(definition.Base, arguments);
        }
        return null;
    }

    static BirFunctionDeclaration BuildSourceBridge(TypeNode.Fqn application, TypeNode[] ownerArguments,
        BirFunctionDeclaration slot, TypeNode[] parameters, TypeNode result, SourceMethodMatch target)
    {
        var bridgeParameters = parameters.Select((type, index) => {
            var source = slot.Params.Value[index];
            var parameter = new BirParameter { Name = source.Name.HasValue ? source.Name.Value : "p" + index,
                Type = BirGraphValue.CopyType(type) };
            if (source.NullableGeneric.HasValue) parameter.NullableGeneric = BirGraphValue.CopyType(SupertypeGraph.SubstOwnerTvs(source.NullableGeneric.Value, ownerArguments));
            return parameter;
        }).ToArray();
        var arity = slot.TypeParams.OrEmpty().Length;
        var suspend = slot.Mods.OrDefault()?.Suspend.OrDefault() == true;
        var call = ClrMemberResolution.LocalForwardingCall(target.ConstructedOwner, target.Method, virtualDispatch: false,
            bridgeParameters.Select(parameter => (IBirExpression)new BirLocal { Binding = parameter.Binding }).ToArray(),
            target.Method.Params.Value.Select(parameter => BirGraphValue.CopyType(parameter.Type.OrDefault())).ToArray(),
            BirGraphValue.CopyType(result)) with { Sty = BirGraphValue.CopyType(result), DynRet = BirGraphValue.CopyType(result) };
        if (suspend) call.SuspendCall = true;
        if (arity > 0) call.TypeArgs = Enumerable.Range(0, arity).Select(index => (TypeNode)new TypeNode.Tv("method", index)).ToArray();
        var bridge = new BirFunctionDeclaration { Name = slot.Name, Static = false, Override = false, Virtual = true,
            Abstract = false, Vis = "public", Params = bridgeParameters, Ret = BirGraphValue.CopyType(result),
            Body = result is TypeNode.Fqn { Name: "kotlin.Unit" }
                ? new IBirStatement[] { new BirExpressionStatement { Expr = call } }
                : new IBirStatement[] { new BirReturn { Value = call } },
            Attrs = Array.Empty<BirAttribute>() };
        if (suspend)
        {
            bridge.Mods = new BirModifiers { Suspend = true };
            bridge.SuspendRet = BirGraphValue.CopyType(result);
            bridge.SuspendResult = BirGraphValue.CopyType(SupertypeGraph.SubstOwnerTvs(slot.SuspendResult.OrDefault()
                ?? throw new InvalidOperationException("inherited suspend bridge has no logical slot result"), ownerArguments));
        }
        if (slot.NullableGenericRet.HasValue) bridge.NullableGenericRet = BirGraphValue.CopyType(SupertypeGraph.SubstOwnerTvs(slot.NullableGenericRet.Value, ownerArguments));
        if (slot.TypeParams.HasValue)
            bridge.TypeParams = KotlinOverrideSlotBridge.SubstituteOwnerTypeParameterConstraints(slot.TypeParams.Value, ownerArguments);
        if (!suspend && arity != 0) bridge.MaterialFrameOrigin = slot.DeclarationId.OrDefault();
        AttachSelectedSourceSlot(bridge, application, ownerArguments, slot, parameters.Length, result);
        return MaterializedExecutable.NormalizeSource(bridge);
    }

    static void AttachSelectedSourceSlot(BirFunctionDeclaration bridge, TypeNode.Fqn application, TypeNode[] ownerArguments,
        BirFunctionDeclaration slot, int parameterCount, TypeNode result)
    {
        bridge.Overrides = bridge.Overrides.OrEmpty().Append(new BirOverride {
            Owner = BirGraphValue.CopyType(application), Member = slot.Name, Kind = "method", Arity = parameterCount,
            DeclarationId = slot.DeclarationId.OrDefault()
                ?? throw new InvalidOperationException($"bir2cir: inherited source slot '{slot.Name.OrDefault()}' has no declaration identity"),
        }).ToArray();
        if (slot.Mods.OrDefault()?.Suspend.OrDefault() != true)
        {
            bridge.PhysicalSlotBridge = true;
            var descriptor = new BirMethodImpl { Owner = BirGraphValue.CopyType(application), Member = slot.Name,
                Arity = slot.TypeParams.OrEmpty().Length,
                Params = slot.Params.Value.Select(parameter => SupertypeGraph.SubstOwnerTvs(FunctionSignatureIdentity.SignatureType(parameter), ownerArguments)).ToArray(),
                Ret = BirGraphValue.CopyType(result),
                LocalOverrideTarget = slot.DeclarationId.OrDefault() };
            if (slot.TypeParams.OrEmpty() is { Length: > 0 } typeParameters)
                descriptor.TypeParams = KotlinOverrideSlotBridge.SubstituteOwnerTypeParameterConstraints(typeParameters, ownerArguments);
            KotlinOverrideSlotBridge.AddSourceImpl(bridge, descriptor, true);
            DeclarationSignatureIdentity.RecordSelectedImplementationSlot(bridge, slot);
        }
    }
}
