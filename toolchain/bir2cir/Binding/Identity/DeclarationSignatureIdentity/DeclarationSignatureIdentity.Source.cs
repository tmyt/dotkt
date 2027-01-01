using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class DeclarationSignatureIdentity
{
    internal static void ApplyAll(IReadOnlyList<BirFileDeclaration> roots, SignatureAllocationPlan plan,
        Action<BirFileDeclaration, IReadOnlyList<IBirTypeDeclaration>> retireTypes, ReferenceMetadataIndex refs = null,
        Action<BirFileDeclaration, IBirTypeDeclaration, IReadOnlyList<BirFunctionDeclaration>> publishMethods = null,
        ValueTypeOracle isValue = null)
    {
        ArgumentNullException.ThrowIfNull(retireTypes);
        var usedMarkers = new HashSet<string>(StringComparer.Ordinal);
        var localSlots = new Dictionary<MethodDefinitionIdentity, TypeNode[]>();
        var localDeclarationSlots = new Dictionary<string, TypeNode[]>(StringComparer.Ordinal);
        void Parameters(BirParameter[] parameters, TypeNode[] selected)
        {
            if (parameters.Length != selected.Length)
                throw new InvalidOperationException("Generic signature allocation changed parameter arity");
            for (var index = 0; index < parameters.Length; index++)
                parameters[index].Type = BirGraphValue.CopyType(WithIdentityModifiers(selected[index],
                    parameters[index].Type.OrDefault(), parameters[index].FunctionSignatureType.OrDefault()));
        }
        void Walk(BirGraphValue node)
        {
            if (node == null || node is IBirExecutablePayload) return;
            if (node is BirFunctionDeclaration accessor
                && (accessor.UnsafeTargetDeclarationId.OrDefault() ?? accessor.UnsafeSignatureTargetDeclarationId.OrDefault()) is string targetId
                && plan.Parameters.TryGetValue(targetId, out var targetTypes) && accessor.Params.HasValue)
            {
                var offset = accessor.Params.Value.Length - targetTypes.Length;
                if (offset is < 0 or > 1)
                    throw new InvalidOperationException("UnsafeAccessor signature differs from its selected declaration");
                for (var index = 0; index < targetTypes.Length; index++)
                {
                    var parameter = accessor.Params.Value[index + offset];
                    parameter.Type = BirGraphValue.CopyType(WithIdentityModifiers(targetTypes[index],
                        parameter.Type.OrDefault(), parameter.FunctionSignatureType.OrDefault()));
                }
            }
            if (node is BirFunctionDeclaration method)
                method.UnsafeSignatureTargetDeclarationId = default;
            if (node.DeclarationIdentityFact.OrDefault() is string id && plan.Parameters.TryGetValue(id, out var types))
                switch (node)
                {
                    case BirFunctionDeclaration declaration when declaration.Params.HasValue:
                        declaration.DeclarationSignatureAllocation = true;
                        Parameters(declaration.Params.Value, types);
                        // The collision plan does not own modifier order on the
                        // live MethodDef. Include its pending callback modifier.
                        var signature = declaration.Params.Value.Select(FunctionSignatureIdentity.SignatureType).ToArray();
                        if (declaration.LocalMethodDefinition is { } local) localSlots.Add(local, signature);
                        localDeclarationSlots.Add(id, signature);
                        break;
                    case BirConstructor declaration when declaration.Params.HasValue:
                        Parameters(declaration.Params.Value, types); break;
                    case BirCallStatic call: call.CalleeParams = CopyTypes(types); break;
                    case BirCallInstance call: call.CalleeParams = CopyTypes(types); break;
                    case BirConstrainedCall call: call.CalleeParams = CopyTypes(types); break;
                    case BirNewDelegate call: call.CalleeParams = CopyTypes(types); break;
                    case BirNewBoundDelegate call: call.CalleeParams = CopyTypes(types); break;
                }
            if (node is BirNew creation && creation.ConstructorDeclarationId.OrDefault() is string constructorId
                && plan.Parameters.TryGetValue(constructorId, out var constructorTypes)) creation.MemberSignature = CopyTypes(constructorTypes);
            if (node is BirConstructor constructor && constructor.DelegationDeclarationId.OrDefault() is string delegationId
                && plan.Parameters.TryGetValue(delegationId, out var delegationTypes)) constructor.DelegationSig = CopyTypes(delegationTypes);
            switch (node)
            {
                case BirParameter parameter:
                    // Selected custom modifiers own their marker even when the
                    // signature needed no additional collision discriminator.
                    for (var slot = parameter.Type.OrDefault(); slot is TypeNode.Mod modifier; slot = modifier.Of)
                        if (modifier.M is TypeNode.Fqn { DeclarationAssembly: null } selected && Markers.ContainsKey(selected.Name))
                            usedMarkers.Add(selected.Name);
                    if (parameter.NominalParameterSignatureIdentity.OrDefault() is TypeNode.Fqn nominal
                        && parameter.FunctionSignatureType.OrDefault() == nominal)
                        usedMarkers.Add(nominal.Name);
                    parameter.GenericParameterSignatureBounds = default; parameter.NominalParameterSignatureIdentity = default; break;
                case BirLambdaParameter parameter:
                    parameter.GenericParameterSignatureBounds = default; parameter.NominalParameterSignatureIdentity = default; break;
            }
            node.VisitOwnChildSlots((_, role, slot) => {
                if (role != BirGenericFrameRole.FrozenSourceFact) Walk(slot.Value);
            });
        }
        foreach (var root in roots) Walk(root);
        // A managed-reference invoker is a static view of its selected slot,
        // not an independent overload. Complete the pair together, including
        // any pending callback discriminator, before either graph is named.
        foreach (var owner in roots.SelectMany(file => file.Types.OrEmpty()).OfType<BirInterfaceDefinition>())
        {
            if (owner.ManagedReferenceContract.OrDefault() is not { } contract) continue;
            var invoker = owner.Methods.Value.Single(method =>
                method.RoundtripDeclarationIdentity.OrDefault()?.DeclarationId.OrDefault() == contract.InvokerId.Value);
            var slot = owner.Methods.Value.Single(method =>
                (method.DeclarationId.OrDefault() ?? method.RoundtripDeclarationIdentity.OrDefault()?.DeclarationId.OrDefault()) == contract.SlotId.Value);
            for (var i = 0; i < slot.Params.Value.Length; i++)
            {
                var input = slot.Params.Value[i];
                var forwarded = invoker.Params.Value[i + 1]; // receiver precedes the slot parameters
                forwarded.Type = BirGraphValue.CopyType(FunctionSignatureIdentity.SignatureType(input));
                forwarded.FunctionSignatureType = default;
            }
        }
        // Finalize already selected MethodImpl signatures before allocating
        // names, on both the collision graph and the actual graph. Inherited
        // adapters may have a MethodDef link but no authored override ID.
        foreach (var file in roots)
        foreach (var owner in file.Types.OrEmpty())
        foreach (var body in owner.Methods.OrEmpty())
        {
            if (!body.PhysicalSlotBridge.OrDefault() && body.DeclarationId.HasValue) continue;
            var edges = body.ClrInterfaceImpls.OrEmpty().Select(edge => (Edge: edge, Interface: true))
                .Concat(body.ClrBaseImpls.OrEmpty().Select(edge => (Edge: edge, Interface: false))).ToArray();
            if (edges.Length == 0) continue;
            var refine = false;
            foreach (var (edge, _) in edges)
            {
                // The selected MethodDef is sufficient. A physical slot can belong to the runtime image,
                // with no Kotlin declaration in the compile-time catalog. Its modifiers still define the ABI.
                var signature = edge.LocalMethodDefinition is { } local ? localSlots.GetValueOrDefault(local)
                    : edge.LocalOverrideTarget is { } id ? localDeclarationSlots.GetValueOrDefault(id)
                    : edge.SelectedReferenceMethod is { } selected ? refs?.EmittedMethodSignature(selected).Parameters : null;
                if (signature == null || !signature.Any(t => t is TypeNode.Mod)) continue;
                var arguments = ((TypeNode.Fqn)edge.Owner.Value).Args ?? [];
                edge.Params = signature.Select(t => SupertypeGraph.SubstOwnerTvs(t, arguments)).ToArray();
                refine = true;
            }
            if (!refine) continue;

            // A body is initially reusable across slots with the same value ABI. Late allocations can
            // distinguish those slots. Partition by the completed modifier chains, not by the order
            // of the edges. An unchanged edge already carries its independently selected signature.
            var operands = body.Params.OrEmpty();
            TypeNode[] BodySignature(BirMethodImpl edge) => edge.Params.Value.Select((slot, index) =>
                ApplySlotModifiers(slot, SignatureValueTypes.Of(operands[index].Type.Value))).ToArray();
            var groups = edges.Select(row => (row.Edge, row.Interface, Signature: BodySignature(row.Edge)))
                .GroupBy(row => DeclarationIdentityBinding.PhysicalSignature(body.TypeParams.OrEmpty().Length,
                    row.Signature, body.Ret.Value, refs), StringComparer.Ordinal)
                // Keep the class slot on the original getter that owns MethodSemantics. The other
                // MethodDefs are relays, not additional PropertyDefs or copies of executable bodies.
                .OrderByDescending(group => group.Any(row => !row.Interface))
                .ThenBy(group => group.Key, StringComparer.Ordinal).ToArray();
            var primary = groups[0].First().Signature;
            for (var i = 0; i < primary.Length; i++)
            {
                operands[i].Type = primary[i];
                operands[i].FunctionSignatureType = default;
            }
            // The collision projection consumes only the original MethodDef's signature.
            // Relays, and the moves of their actual selected edges, are live graph births.
            if (groups.Length == 1 || publishMethods == null) continue;

            Attach(body, groups[0]);
            foreach (var group in groups.Skip(1))
            {
                var prefix = body.Name.Value + "$slot";
                var ordinal = 0;
                string name;
                do name = prefix + ordinal++; while (owner.Methods.Value.Any(method => method.Name.Value == name));
                var relay = KotlinOverrideSlotBridge.BuildSignatureBridgeSource(owner, body,
                    group.First().Signature, body.Ret.Value, name, isValue, refs);
                relay.OverrideAdapterGroup = body.OverrideAdapterGroup;
                if (KotlinPropertyAccessors.TryIdentity(body, out var property, out var accessor)
                    && body.KotlinPropertyAccessorCarrier.OrDefault()?.SourceAssociation.OrDefault() is { } association)
                    KotlinPropertyAccessors.MarkExactInterfaceBridgeProperty(relay, property, accessor, association);
                Attach(relay, group);
                owner.Methods = owner.Methods.Value.Append(relay).ToArray();
                publishMethods(file, owner, [relay]);
            }

            static void Attach(BirFunctionDeclaration method, IEnumerable<(BirMethodImpl Edge, bool Interface, TypeNode[] Signature)> slots)
            {
                method.ClrInterfaceImpls = slots.Where(row => row.Interface).Select(row => row.Edge).ToArray();
                method.ClrBaseImpls = slots.Where(row => !row.Interface).Select(row => row.Edge).ToArray();
            }
        }
        foreach (var type in plan.Parameters.Values.SelectMany(value => value))
            BirGraphNameFields.VisitTypeStrings(type, name => { if (Markers.ContainsKey(name)) usedMarkers.Add(name); });
        foreach (var root in roots)
        {
            var removed = root.Types.OrEmpty().Where(type => type.Name.OrDefault() is string name
                && Markers.ContainsKey(name) && !usedMarkers.Contains(name)).ToArray();
            if (removed.Length == 0) continue;
            // The producer's marker registry selects these exact owned rows.
            // Report before detaching; no source membership is recaptured here.
            retireTypes(root, removed);
            root.Types = root.Types.Value.Where(type => !removed.Any(value => ReferenceEquals(value, type))).ToArray();
        }
    }

    static TypeNode ApplySlotModifiers(TypeNode signature, TypeNode value) =>
        signature is TypeNode.Mod m
            ? new TypeNode.Mod(m.Req, BirGraphValue.CopyType(m.M), ApplySlotModifiers(m.Of, value))
            : value;

    static TypeNode[] CopyTypes(IEnumerable<TypeNode> types) => types.Select(BirGraphValue.CopyType).ToArray();
}
