using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class DeclarationSignatureIdentity
{
    internal static void ApplyAll(IReadOnlyList<BirFileDeclaration> roots, SignatureAllocationPlan plan,
        Action<BirFileDeclaration, IReadOnlyList<IBirTypeDeclaration>> retireTypes, ReferenceMetadataIndex refs = null)
    {
        ArgumentNullException.ThrowIfNull(retireTypes);
        var usedMarkers = new HashSet<string>(StringComparer.Ordinal);
        var localSlots = new Dictionary<MethodDefinitionIdentity, TypeNode[]>();
        var localDeclarationSlots = new Dictionary<string, TypeNode[]>(StringComparer.Ordinal);
        var adapters = new List<BirFunctionDeclaration>();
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
            {
                method.UnsafeSignatureTargetDeclarationId = default;
                if ((method.PhysicalSlotBridge.OrDefault() || !method.DeclarationId.HasValue)
                    && (method.ClrInterfaceImpls.HasValue || method.ClrBaseImpls.HasValue))
                    adapters.Add(method);
            }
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
        // Finalize already selected MethodImpl signatures before allocating
        // names, on both the collision graph and the actual graph. Inherited
        // adapters may have a MethodDef link but no authored override ID.
        foreach (var body in adapters)
        foreach (var edge in body.ClrInterfaceImpls.OrEmpty().Concat(body.ClrBaseImpls.OrEmpty()))
        {
            // The selected MethodDef is sufficient. A physical slot can
            // belong to the runtime image, with no Kotlin declaration in
            // the compile-time catalog. Its modifiers still define the ABI.
            var signature = edge.LocalMethodDefinition is { } local ? localSlots.GetValueOrDefault(local)
                : edge.LocalOverrideTarget is { } id ? localDeclarationSlots.GetValueOrDefault(id)
                : edge.SelectedReferenceMethod is { } selected ? refs?.EmittedMethodSignature(selected).Parameters : null;
            if (signature == null || !signature.Any(t => t is TypeNode.Mod)) continue;
            var arguments = ((TypeNode.Fqn)edge.Owner.Value).Args ?? [];
            var closed = signature.Select(t => SupertypeGraph.SubstOwnerTvs(t, arguments)).ToArray();
            // A forwarding MethodDef implements the selected, complete
            // signature. Its callback modifier is already present there (a
            // referenced CLR delegate need not look like the local Fn node).
            // Transfer the whole outer chain once, retaining the value below.
            var operands = body.Params.OrEmpty();
            for (var i = 0; i < closed.Length; i++)
            {
                var operand = operands[i];
                var value = operand.Type.Value;
                while (value is TypeNode.Mod current) value = current.Of;
                operand.Type = ApplySlotModifiers(closed[i], value);
                operand.FunctionSignatureType = default;
            }
            edge.Params = CopyTypes(closed);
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
