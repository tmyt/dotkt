using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

sealed partial class ValueRepresentationLowering
{
    // These are continuing declarations, not reconstructed source headers. The
    // callback observes the producer's exact selection before it removes it.
    internal void SynthesizeSlots(IReadOnlyList<BirFileDeclaration> roots, ValueTypeOracle isValue,
        Action<IBirTypeDeclaration, IReadOnlyList<BirFunctionDeclaration>, IReadOnlyList<BirPropertyDeclaration>> retireMembers,
        Action<IBirTypeDeclaration, IReadOnlyList<BirFunctionDeclaration>> appendedMethods,
        AliasDeclarationTransitions aliasTransitions = null)
    {
        if (members.Count == 0) return;
        if (sourceCompleted) throw new InvalidOperationException("Source nominal slots used after declaration handoff");
        var selection = KotlinOverrideSlotBridge.CreateSourceSelection(roots);
        var definitions = selection.Definitions;
        var actual = selection.Declarations;
        var localTypes = definitions.Keys.ToHashSet(StringComparer.Ordinal);
        var completed = new HashSet<string>(StringComparer.Ordinal);
        var active = new HashSet<string>(StringComparer.Ordinal);
        var bridges = new Dictionary<(string Owner, string Slot), BirFunctionDeclaration>();
        var physicalSlots = new Dictionary<string, (ReferenceMetadataIndex.MetadataMethodSlot? Referenced,
            MethodDefinitionIdentity Local)>(StringComparer.Ordinal);
        static bool Selects(IEnumerable<BirOverride> facts, string identity)
            => facts.Any(fact => fact.DeclarationId.OrDefault() == identity);
        void Apply(SupertypeGraph.Def cls)
        {
            if (completed.Contains(cls.Name) || cls.Kind != "class" || aliases.ContainsKey(cls.Name)) return;
            if (!active.Add(cls.Name)) throw new InvalidOperationException("Cyclic nominal-slot base graph");
            if (cls.Base != null && definitions.TryGetValue(cls.Base.Name, out var parent)) Apply(parent);
            var owner = actual[cls.Name];
            var reachable = SupertypeGraph.Reachable(cls, definitions, refs).Select(edge => edge.spec.Name)
                .ToHashSet(StringComparer.Ordinal);
            var inheritedFacts = owner is BirClassDefinition type
                ? type.InheritedClassMethods.OrEmpty().Select(fact => fact.Overrides.OrEmpty())
                    .Concat(type.InheritedDefaultAccessors.OrEmpty().Select(fact => fact.Overrides.OrEmpty()))
                    .Concat(type.InheritedDefaultMethods.OrEmpty().Select(fact => fact.Overrides.OrEmpty()))
                : Enumerable.Empty<BirOverride[]>();
            foreach (var overrides in owner.Methods.OrEmpty().Select(method => method.Overrides.OrEmpty()).Concat(inheritedFacts))
            foreach (var marker in overrides)
                if (marker.DeclarationId.HasValue && members.TryGetValue(marker.DeclarationId.Value, out var selected))
                    reachable.Add(selected.Owner);
            var sourceMembers = members.Where(member => reachable.Contains(member.Value.Owner)
                && aliases.ContainsKey(member.Value.Owner)).ToArray();
            var inheritedImplementations = sourceMembers.Length == 0 ? null
                : KotlinOverrideSlotBridge.SelectedInheritedImplementationsSource(owner, selection, refs, isValue,
                    (facts, _) => sourceMembers.Any(source => Selects(facts, source.Key)), aliasTransitions);
            foreach (var (sourceId, source) in sourceMembers)
            {
                var split = source.Slot.LastIndexOf('.');
                var slotOwner = source.Slot[..split];
                var slotMember = source.Slot[(split + 1)..];
                if (!physicalSlots.TryGetValue(sourceId, out var selected))
                {
                    // A slot produced by this stdlib compilation is local.
                    // Imported policies bind in the selected stdlib image.
                    if (locals.ContainsKey(sourceId) && actual.TryGetValue(slotOwner, out var localOwner))
                    {
                        var slot = localOwner.Methods.OrEmpty().Single(method =>
                            !method.Static.OrDefault() && method.Name.OrDefault() == slotMember);
                        selected.Local = RuntimeMethodDefinitions.IdentityOf(slot);
                    }
                    else selected.Referenced = refs?.PhysicalValueSlot(slotOwner, slotMember)
                        ?? throw new InvalidOperationException($"The selected stdlib does not define nominal slot '{source.Slot}'");
                    physicalSlots.Add(sourceId, selected);
                }
                var selectedSlot = selected.Referenced;
                var slotType = selectedSlot is { } slotDeclaration
                    ? slotDeclaration.Owner.Owner with { Assembly = refs.LinkAssemblyName(slotDeclaration.Owner.Owner.Assembly) }
                    : new TypeNode.Fqn(slotOwner);
                var own = owner.Methods.OrEmpty().Where(method => !method.Static.OrDefault()
                    && Selects(method.Overrides.OrEmpty(), sourceId)).ToArray();
                if (own.Length > 1) throw new InvalidOperationException("Ambiguous selected nominal-slot implementation");
                BirFunctionDeclaration inheritedLocal = null;
                ReferenceMetadataIndex.MetadataMethodSlot? inheritedReference = null;
                var inheritedAbstract = false;
                TypeNode.Fqn inheritedOwner = null;
                foreach (var (baseType, _) in SupertypeGraph.Reachable(cls, definitions, refs).Where(edge => !edge.isInterface))
                {
                    if (baseType.DeclarationAssembly == null && bridges.TryGetValue((baseType.Name, source.Slot), out var local))
                    {
                        inheritedLocal = local; inheritedAbstract = local.Abstract.OrDefault();
                        inheritedOwner = baseType;
                    }
                    else if (selectedSlot is { } slot && refs.DeclaredValueSlotBody(baseType, slot) is { } external)
                    {
                        inheritedReference = external; inheritedAbstract = external.Method.IsAbstract;
                        inheritedOwner = baseType;
                    }
                    if (inheritedOwner != null) break;
                }
                var declaration = source.Method;
                var parameters = declaration.Parameters;
                var arguments = parameters.Select((parameter, index) => (IBirExpression)new BirLocal {
                    Name = "p" + index, Sty = TypeFact(parameter) }).ToArray();
                var target = own.SingleOrDefault();
                // An explicit inherited map can satisfy the slot without
                // exposing its body for a cross-assembly nonvirtual call.
                if (target == null && inheritedReference is { } mapped
                    && !ClrMemberResolution.IsPublicOrProtected(mapped.Method)) continue;
                var selectedBodies = target == null && (inheritedOwner == null || inheritedAbstract)
                    ? inheritedImplementations?.Where(selected => refs?.UsesObjectValueSlots(selected.Owner) != true
                        && Selects(selected.Overrides, sourceId)).ToArray() : null;
                if (selectedBodies?.Length > 1) throw new InvalidOperationException("Ambiguous selected inherited value implementation");
                var hasSelectedBody = selectedBodies?.Length == 1;
                if (target != null && target.Overrides.HasValue
                    && target.Overrides.Value.Select(marker => marker.DeclarationId.OrDefault()).Where(id => id != null).All(members.ContainsKey))
                    target.IndependentAliasSlot = true;
                var abstractSlot = target != null ? target.Abstract.OrDefault()
                    : hasSelectedBody ? false : inheritedOwner != null ? inheritedAbstract : declaration.Abstract;
                IBirExpression forwarded = null;
                if (!abstractSlot && !hasSelectedBody)
                {
                    if (target != null || inheritedOwner != null)
                    {
                        var localBody = target ?? inheritedLocal;
                        var reference = inheritedReference is { } body && localBody == null
                            ? ClrMemberReferences.MemberRefOf(refs, localTypes, body.Method, MemberRefNode.Kinds.Method,
                                body.Owner.Definition, body.Owner.Owner.Args) : null;
                        var call = new BirCallInstance {
                            OwnerType = target != null ? new TypeNode.Fqn(cls.Name, cls.Arity == 0 ? null
                                : Enumerable.Range(0, cls.Arity).Select(index => (TypeNode)new TypeNode.Tv("type", index)).ToArray())
                                : reference != null ? ClrMemberResolution.ExactDeclaringOwner(reference) : BirGraphValue.CopyType(inheritedOwner),
                            Method = localBody != null ? localBody.ExplicitClrName.HasValue ? localBody.ExplicitClrName : localBody.Name
                                : OptionalField<string>.Of(reference.Name),
                            Recv = new BirThis(), Args = arguments, Sig = parameters.Select(BirGraphValue.CopyType).ToArray(),
                            Ret = TypeFact(declaration.Return), Virtual = target != null, ClrOwnerResolved = true,
                        };
                        if (target == null) call.Super = true;
                        if (reference != null)
                        {
                            call.MemberRef = BirMemberReference.FromPhysical(reference);
                            call.DotktDeclarationIdentityBound = true;
                        }
                        else call.DeclarationId = localBody.DeclarationId.OrDefault()
                            ?? throw new InvalidOperationException("Selected local nominal-slot implementation has no declaration ID");
                        forwarded = call;
                    }
                    else forwarded = DefaultCallValue(source.Owner, declaration, new BirThis(), arguments);
                }
                var name = "dotkt$value$" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                    System.Text.Encoding.UTF8.GetBytes(source.Slot))).ToLowerInvariant()[..16];
                var implementation = new BirMethodImpl {
                    Owner = BirGraphValue.CopyType(slotType), Member = slotMember, Arity = 0,
                    Params = parameters.Select(BirGraphValue.CopyType).ToArray(), Ret = TypeFact(declaration.Return),
                    SelectedReferenceMethod = selectedSlot?.Method,
                    LocalMethodDefinition = selected.Local,
                };
                var bridge = new BirFunctionDeclaration {
                    Name = name, Static = false, Virtual = true,
                    Override = inheritedLocal != null || inheritedReference is { } existing
                        && existing.Method.IsVirtual && !existing.Method.IsFinal && existing.Method.Name == name
                        && ClrMemberResolution.IsPublicOrProtected(existing.Method),
                    DeclarationId = DeclarationIdentityBinding.PhysicalOnlyId(sourceId, "value-slot:" + cls.Name),
                    Abstract = abstractSlot, Vis = "protected", Generated = true,
                    Params = parameters.Select((parameter, index) => new BirParameter {
                        Name = "p" + index, Type = TypeFact(parameter) }).ToArray(),
                    Ret = TypeFact(declaration.Return),
                    Body = abstractSlot || hasSelectedBody ? Array.Empty<IBirStatement>()
                        : new IBirStatement[] { new BirReturn { Value = Value(forwarded) } },
                    Attrs = Array.Empty<BirAttribute>(), ClrInterfaceImpls = new[] { implementation },
                };
                if (hasSelectedBody)
                {
                    var selectedBody = selectedBodies[0];
                    var body = KotlinOverrideSlotBridge.BuildBridgeSource(owner, selectedBody,
                        parameters, declaration.Return, name, isValue, refs, selectedBody.Owner,
                        virtualCall: !selectedBody.IsDefault,
                        callMember: selectedBody.Method.ExplicitClrName.OrDefault() ?? selectedBody.Method.Name.OrDefault());
                    bridge.Params = body.Params;
                    bridge.Body = body.Body;
                }
                RoundtripMetadata.PublishPhysicalMethodDefinition(bridge,
                    DeclarationIdentityBinding.PhysicalOnlyId(sourceId, "nominal-slot:" + cls.Name));
                MaterializedExecutable.NormalizeSource(bridge);
                owner.Methods = owner.Methods.OrEmpty().Append(bridge).ToArray();
                appendedMethods?.Invoke(owner, new[] { bridge });
                bridges[(cls.Name, source.Slot)] = bridge;
                // For linked slots the shared MethodImpl coverage adds the
                // required direct or inherited edge, once and with its scope.
                if (selectedSlot == null && !owner.Interfaces.OrEmpty().Contains(slotType))
                    owner.Interfaces = owner.Interfaces.OrEmpty().Append(BirGraphValue.CopyType(slotType)).ToArray();
            }
            var placeholders = owner.Methods.OrEmpty().Where(method => method.Abstract.OrDefault()
                && SelectedAdapter(method.DeclarationId.OrDefault(), method.Overrides.OrEmpty().Select(marker => marker.DeclarationId.OrDefault())) != null
                && method.Overrides.OrEmpty().Select(marker => marker.DeclarationId.OrDefault()).Where(id => id != null).All(members.ContainsKey)).ToArray();
            var associations = placeholders.Select(method => method.PropertyAssociation.OrDefault())
                .Where(value => value != null).ToHashSet(StringComparer.Ordinal);
            var properties = owner.Properties.OrEmpty().Where(property => associations.Contains(property.PropertyAssociation.OrDefault())).ToArray();
            if (placeholders.Length != 0 || properties.Length != 0)
            {
                retireMembers?.Invoke(owner, placeholders, properties);
                owner.Methods = owner.Methods.OrEmpty().Where(method => !placeholders.Contains(method, ReferenceEqualityComparer.Instance)).ToArray();
                if (properties.Length != 0)
                    owner.Properties = owner.Properties.Value.Where(property => !properties.Contains(property, ReferenceEqualityComparer.Instance)).ToArray();
            }
            active.Remove(cls.Name);
            completed.Add(cls.Name);
        }
        foreach (var cls in definitions.Values) Apply(cls);
    }

    static OptionalField<TypeNode> TypeFact(TypeNode type) => type == null
        ? OptionalField<TypeNode>.Null : OptionalField<TypeNode>.Of(BirGraphValue.CopyType(type));
}
