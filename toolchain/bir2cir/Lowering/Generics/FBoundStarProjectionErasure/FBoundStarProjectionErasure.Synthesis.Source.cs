using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class FBoundStarProjectionErasure
{
    internal static void SynthesizeSource(Owner owner, CarrierRealizationContext context)
    {
        var root = context.Root(owner);
        var definition = context.Definition(owner);
        if (!root.Types.HasValue || root.Types.Value.Any(type => type.Name.OrDefault() == owner.ErasedName)) return;
        var inherited = new List<TypeNode>();
        foreach (var (type, isInterface, copiedReferenceInterface) in CarrierAncestorCandidates(
            definition.Base.OrDefault(), definition.Interfaces.OrEmpty(), context.Demand.BaseContracts[owner.Name]))
            if (SelectCarrierAncestor(type, isInterface, copiedReferenceInterface, context.Values,
                candidate => context.Projection.TryExistentialCarrier(candidate, out var carrier) ? carrier : null)
                is { } selected && !inherited.Contains(selected.Type))
                inherited.Add(BirGraphValue.CopyType(selected.Type));
        var locals = context.SourceDefinitions.Keys.ToHashSet(StringComparer.Ordinal);
        string PhysicalKey(TypeNode type) => TypeNode.ToJson(BirTypeLowering.CanonicalPhysicalSlotType(
            BirTypeLowering.LowerPhysicalType(type,
                new BirTypeLowering.PhysicalTypeContext(context.References, aliases: context.Aliases, localTypes: locals),
                typeArg: false)));
        inherited = inherited.GroupBy(PhysicalKey, StringComparer.Ordinal)
            .Select(group => BirGraphValue.CopyType(group.First())).ToList();
        var methods = new List<BirFunctionDeclaration>();
        var privateMethods = new List<BirFunctionDeclaration>();
        TypeNode.Fqn privateOwner = null;
        var inheritedMethods = new List<InheritedBaseSlot>();
        var methodProofSources = new List<(BirFunctionDeclaration Slot, BirFunctionDeclaration Source)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (definition.Methods.HasValue)
        {
            var originals = definition.Methods.Value.Where(method => !method.Static.OrDefault()
                && !NullableRepresentationViews.IsPrivateBodyEntry(method)).ToArray();
            // A synthesized accessor is private even for a published field.
            // Its operation belongs to the selected field, not to the accessor.
            var localFields = definition.Fields.OrEmpty().Where(field => field.Vis.OrDefault() == "private")
                .Select(LocalFieldDefinitions.IdentityOf).ToHashSet();
            // A class supplies this implementation to every subtype. Do not add
            // an inaccessible base to an interface: a separate C# compiler can
            // copy that base into its implementing type's InterfaceImpl table.
            bool ProducerOnly(BirFunctionDeclaration method) =>
                definition is BirClassDefinition && method.Vis.OrDefault() == "private" &&
                (method.LocalMethodDefinition?.ProjectedField is not { } field || localFields.Contains(field));
            bool NeedsOwnSlot(BirFunctionDeclaration method) => ContainsOwnerTvInSourceSignature(method)
                || method.Vis.OrDefault() is not (null or "public") || method.ExplicitClrName.HasValue
                || method.FakeOverride.OrDefault() || context.Overloads.FindMethod(method)?.NeedsOwnSlot == true;
            var dedicated = originals.Where(NeedsOwnSlot).ToHashSet<BirFunctionDeclaration>(ReferenceEqualityComparer.Instance);
            var collisions = originals.Where(method => !dedicated.Contains(method))
                .GroupBy(SourceMethodKey).Where(group => group.Count() > 1).SelectMany(group => group)
                .ToHashSet<BirFunctionDeclaration>(ReferenceEqualityComparer.Instance);
            foreach (var method in originals)
            {
                var requiresBridge = dedicated.Contains(method) || collisions.Contains(method);
                var bridgeName = requiresBridge ? StarMethodNameSource(owner.Name, method, context) : null;
                var slot = InterfaceSlotSource(method, bridgeName,
                    owner.Name, context);
                var original = context.Bindings.GetCapturedSource(method);
                var row = new SourceSlot(original, slot, context.Surface.Signatures.GetSourceSignature(original));
                // Every row is a selection target: a declaration whose slot is not attached would leave its uses
                // without a target. Source collisions are renamed above, so two rows never share one erased slot.
                context.Declarations.Add(owner, row, context.References);
                var key = SourceMethodKey(slot)
                    ?? throw new InvalidOperationException($"bir2cir: existential slot for '{owner.Name}' has no name");
                if (!seen.Add(key))
                    throw new InvalidOperationException($"bir2cir: two declarations of '{owner.Name}' erase to the existential slot '{key}'");
                PublishNativeCarrierSlot(method, slot, owner.Name);
                var selectedId = method.DeclarationId.OrDefault()
                    ?? method.RoundtripDeclarationIdentity.OrDefault()?.DeclarationId.OrDefault();
                var producerOnly = ProducerOnly(method);
                if (CreateReferenceContractSource(owner, method.Params.OrEmpty(), selectedId,
                    slot, context, producerOnly: producerOnly) is { } reference)
                {
                    row.ReferenceContract = reference; row.EmittedSlot = slot;
                    context.NativeProofs.TransferIndependentMethodProofs(method, slot);
                    var bridge = BridgeMethodSource(owner, method, slot, context,
                        bridgeName ?? StarMethodNameSource(owner.Name, method, context), referenceContract: reference);
                    context.AttachMethod(definition, bridge, method);
                    continue;
                }
                if (producerOnly)
                {
                    privateOwner ??= new TypeNode.Fqn(context.Demand.AllocateTypeName(owner.Name + "$access"));
                    row.PrivateOwner = privateOwner;
                    privateMethods.Add(slot);
                    context.Declarations.PrivateAccessSlots.Add(RuntimeMethodDefinitions.IdentityOf(slot),
                        new(owner.ErasedName, privateOwner, method.DeclarationId.OrDefault(),
                            RuntimeMethodDefinitions.IdentityOf(method), slot));
                }
                else methods.Add(slot);
                methodProofSources.Add((slot, method));
                row.EmittedSlot = slot;
                if (requiresBridge)
                {
                    var bridge = BridgeMethodSource(owner, method, slot, context, bridgeName, slotOwner: row.PrivateOwner);
                    row.InterfaceForwarder = bridge;
                    context.AttachMethod(definition, bridge, method);
                }
                else if (definition.Kind.OrDefault() == "interface")
                {
                    var bridge = BridgeMethodSource(owner, method, slot, context, StarMethodNameSource(owner.Name, method, context),
                        slotMemberName: slot.ExplicitClrName.OrDefault() ?? slot.Name.OrDefault());
                    row.InterfaceForwarder = bridge;
                    context.AttachMethod(definition, bridge, method);
                }
                else
                {
                    method.ExistentialCallable = ExistentialCallableRole.DirectImplementation;
                    DeclarationSignatureIdentity.RecordSelectedImplementationSlot(method, slot);
                    // No forwarder separates these declarations. If the implementation
                    // inherits its physical bounds, its carrier must use the same ABI.
                    if (method._ownerConstraintOverrideBounds.HasValue)
                        slot.ImplicitExistentialImplementationId = method.DeclarationId.OrDefault();
                }
            }
            foreach (var (declaringName, method) in InheritedConcreteBaseMethodsSource(owner, context.Demand))
            {
                if (method.TypeParams.OrEmpty().Any(parameter => parameter.Constraints.OrEmpty().Any(ContainsOwnerTv))) continue;
                var bridgeName = StarMethodNameSource(declaringName, method, context, inherited: true);
                var slot = InterfaceSlotSource(method, bridgeName, owner.Name, context, sourceOwner: declaringName);
                var key = SourceMethodKey(slot);
                if (key == null || !seen.Add(key))
                    throw new InvalidOperationException($"duplicate inherited existential slot for '{declaringName}.{bridgeName}'");
                methods.Add(slot);
                methodProofSources.Add((slot, method));
                var bridge = BridgeMethodSource(owner, method, slot, context, bridgeName, new TypeNode.Fqn(declaringName));
                context.AttachMethod(definition, bridge, method);
                inheritedMethods.Add(new(declaringName, method, slot));
            }
            foreach (var inner in context.Owners.Values.Where(candidate => candidate.Needed
                && candidate.SemanticOwner == owner.Name && candidate.Inner))
            {
                var innerDeclaration = context.Definition(inner);
                if (innerDeclaration is BirClassDefinition abstractInner && abstractInner.Abstract.OrDefault()) continue;
                foreach (var constructor in innerDeclaration.Ctors.OrEmpty())
                {
                    var factory = InnerConstructorFactorySource(owner, inner, constructor, context);
                    var key = SourceMethodKey(factory.Slot);
                    if (key == null || !seen.Add(key)) throw new InvalidOperationException(
                        $"duplicate existential inner-constructor factory for '{inner.Name}'");
                    if (CreateReferenceContractSource(owner, factory.Bridge.Params.Value, constructor.DeclarationId,
                        factory.Slot, context) is { } reference)
                    {
                        factory.ReferenceContract = reference;
                        factory.Bridge.ClrInterfaceImpls.Value[0].Owner = BirGraphValue.CopyType(reference.Owner);
                    }
                    else methods.Add(factory.Slot);
                    context.Declarations.Add(owner, factory);
                    RegisterProjectedInnerFactory(owner, inner, constructor, factory, context, methods, seen);
                    context.AttachMethod(definition, factory.Bridge);
                }
            }
        }
        var localName = (definition as BirClassDefinition)?.LocalClassifierName.OrDefault();
        // A function-local view is not a downstream classifier. Keep it in the
        // original access scope, including any protected base interfaces.
        var (scope, visibility) = context.ExistentialPlacement(root, definition);
        if (privateOwner != null)
        {
            var access = new BirInterfaceDefinition {
                Name = privateOwner.Name, Kind = "interface", Vis = "internal", Generated = true,
                Interfaces = Array.Empty<TypeNode>(), Fields = Array.Empty<BirFieldDeclaration>(),
                Ctors = Array.Empty<BirConstructor>(), Properties = Array.Empty<BirPropertyDeclaration>(),
                Methods = privateMethods.ToArray(),
            };
            if (definition.DefinitionKey.HasValue)
                RoundtripMetadata.RecordTypeDefinition(access, owner.Name, "stdlib-existential-private-access");
            if (scope != null) access.NestedIn = scope;
            context.AttachType(root, access);
            definition.Interfaces = definition.Interfaces.OrEmpty().Append(privateOwner).ToArray();
        }
        var erased = new BirInterfaceDefinition {
            Name = owner.ErasedName, Kind = "interface", Generated = true,
            Base = OptionalField<TypeNode>.Null, Interfaces = inherited.ToArray(),
            Fields = Array.Empty<BirFieldDeclaration>(), Ctors = Array.Empty<BirConstructor>(),
            Methods = methods.ToArray(), Properties = Array.Empty<BirPropertyDeclaration>(), Attrs = Array.Empty<BirAttribute>(),
        };
        // The physical generic and its existential interface denote one source classifier.
        // Give reflection the actual allocated token, not a convention for parsing CLR names.
        BirAttribute ClassifierIdentity() => KClassMemberBinding.Identity(context.References,
            owner.ErasedName, owner.Name, localName ?? owner.Name, localName != null);
        if (localName == null) {
            erased.KotlinType = new TypeNode.Fqn(owner.Name, Enumerable.Range(0, owner.Arity)
                .Select(_ => (TypeNode)new TypeNode.Star()).ToArray());
            definition.Attrs = definition.Attrs.OrEmpty().Append(ClassifierIdentity()).ToArray();
        }
        erased.Attrs = new[] { ClassifierIdentity() };
        if (definition.DefinitionKey.HasValue)
            RoundtripMetadata.RecordTypeDefinition(erased, owner.Name, "stdlib-existential-carrier");
        RegisterProjectedStorage(owner, definition, erased, context);
        if (scope != null) erased.NestedIn = scope;
        if (visibility != null) erased.Vis = visibility;
        context.AttachType(root, erased);
        foreach (var slot in inheritedMethods) context.Declarations.Add(owner, slot);
        AddConstructedDispatchView(owner, definition, erased, context);
        // AttachType already captures every actual method, including factory slots
        // with no independent method proofs to transfer.
        foreach (var (slot, source) in methodProofSources)
            context.NativeProofs.TransferIndependentMethodProofs(source, slot);
        if (!definition.Interfaces.OrEmpty().Any(type => type is TypeNode.Fqn named && named.Name == owner.ErasedName))
            definition.Interfaces = definition.Interfaces.OrEmpty().Append(new TypeNode.Fqn(owner.ErasedName)).ToArray();
    }

    internal static IEnumerable<(TypeNode.Fqn Type, bool IsInterface, bool CopiedReferenceInterface)> CarrierAncestorCandidates(
        TypeNode baseType, IEnumerable<TypeNode> interfaces,
        IEnumerable<(TypeNode.Fqn Type, bool IsInterface)> inheritedBaseContracts)
    {
        if (baseType is TypeNode.Fqn parent) yield return (parent, false, false);
        foreach (var face in interfaces.OfType<TypeNode.Fqn>()) yield return (face, true, false);
        foreach (var (type, isInterface) in inheritedBaseContracts)
            yield return (type, isInterface, isInterface && type.DeclarationAssembly != null);
    }

    internal static (TypeNode.Fqn Type, bool Existential)? SelectCarrierAncestor(
        TypeNode.Fqn type, bool isInterface, bool copiedReferenceInterface, GenericRepresentationPolicy values,
        Func<TypeNode.Fqn, TypeNode.Fqn> selectCarrier)
    {
        var closedInterface = isInterface && !ContainsStarOrTypeVariable(type);
        var inherited = closedInterface ? type : selectCarrier(type);
        if (inherited == null) return null;
        // A referenced class already supplies its inaccessible implementation
        // interfaces. The new carrier publishes only the visible contracts, not
        // a copy of those private InterfaceImpl obligations.
        if (copiedReferenceInterface && !values.CanReferenceStorageProof(inherited)) return null;
        return (inherited, !closedInterface);
    }

    static string SourceMethodKey(BirFunctionDeclaration method) => method.Name.OrDefault() is not string name ? null
        : name + "|" + method.TypeParams.OrEmpty().Length + "|"
          + string.Join(";", method.Params.OrEmpty().Select(parameter => TypeNode.ToJson(FunctionSignatureIdentity.SignatureType(parameter))))
          + "|" + KotlinOverrideSlotBridge.MethodTypeParameterShapeKey(method.TypeParams.OrDefault(), Array.Empty<TypeNode>());

    static string StarMethodNameSource(string owner, BirFunctionDeclaration method, CarrierRealizationContext context,
        bool inherited = false)
    {
        var shape = context.Overloads.Method(method);
        var prefix = inherited ? "$star$base$" : "$star$";
        return prefix + shape.LinkageStem + "$" + shape.Suffix(inherited ? "base" : "slot", owner);
    }

    static IEnumerable<(string Name, BirFunctionDeclaration Method)> InheritedConcreteBaseMethodsSource(Owner owner,
        CarrierDemandPlan context)
    {
        var next = ((IBirTypeDeclaration)owner.DefinitionBinding.Source).Base.OrDefault() as TypeNode.Fqn;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (next != null && seen.Add(next.Name))
        {
            if (context.Owners.TryGetLocalOwner(next, out _)
                || !context.Preparation.Bindings.SourceDefinitions.TryGetLocalOwner(next, out var source)) yield break;
            var definition = (IBirTypeDeclaration)source.Source;
            foreach (var method in definition.Methods.OrEmpty())
                if (!method.Static.OrDefault() && method.Vis.OrDefault() != "private") yield return (next.Name, method);
            next = definition.Base.OrDefault() as TypeNode.Fqn;
        }
    }

    static bool ContainsOwnerTvInSourceSignature(BirFunctionDeclaration method) =>
        ContainsOwnerTv(method.NullableGenericRet.OrDefault()) || ContainsOwnerTv(method.NullableGenericSuspendRet.OrDefault())
        || ContainsOwnerTv(method.Ret.OrDefault()) || method.Params.OrEmpty().Any(parameter =>
            ContainsOwnerTv(parameter.NullableGeneric.OrDefault())
            || ContainsOwnerTv(FunctionSignatureIdentity.SelectionType(parameter.KotlinType.OrDefault(), parameter.FunctionSignatureType.OrDefault()))
            || ContainsOwnerTv(parameter.Type.OrDefault()))
        || method.TypeParams.OrEmpty().Any(parameter => parameter.Constraints.OrEmpty().Any(ContainsOwnerTv));
}
