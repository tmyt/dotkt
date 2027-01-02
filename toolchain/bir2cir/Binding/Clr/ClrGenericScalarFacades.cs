using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// The CLR caller supplies exact CLI type arguments. This entry constructs CLR
// evidence, never the original spelling or projections of a Kotlin caller.
sealed partial class ClrGenericScalarFacades
{
    sealed record SourceSlots(int Arity, TypeNode.Tv[] Parameters, TypeNode.Tv Return, int[] Reified,
        bool CompanionExtension, bool Inherited = false, SlotDeclarationOrigin OwnerProof = null,
        IReadOnlyList<TypeNode> NominalInputs = null, SourceDeclarationSignature SurfaceSignature = null, bool OpenArray = false,
        OpenVector[] Vectors = null);
    sealed record SelectedMethod(Owner Owner, BirFunctionDeclaration Method, string Name);
    sealed record FacadeDraft(BirFunctionDeclaration Method, IBirExpression Forwarder,
        SurfaceSlot[] WideAdapters = null, bool NominalView = false, NullableRepresentationFrame ArrayFrame = null);
    sealed record Candidate(SelectedMethod Kotlin, FacadeDraft Facade, CompanionMethods Companion, bool OwnerScalar = false,
        BirFunctionDeclaration WrapperFacade = null, bool Dispatch = false)
    {
        internal SelectedMethod Marker => Companion?.Marker;
    }
    sealed record Publication(SelectedMethod Kotlin, string KotlinName, BirFunctionDeclaration Facade, bool PublicMethod = false,
        bool NominalView = false);
    sealed record Owner(BirFileDeclaration File, IBirTypeDeclaration Type)
    {
        internal string Name => Type == null ? File.FileClass.OrDefault() : Type.Name.OrDefault();
        internal BirFunctionDeclaration[] Methods => Type == null ? File.Methods.OrEmpty() : Type.Methods.OrEmpty();
        internal TypeNode.Fqn Self()
        {
            var arity = Type == null ? 0 : TypeParameterFrame.Count(Type);
            return arity == 0
                ? new TypeNode.Fqn(Name) { LocalDefinition = true }
                : new TypeNode.Fqn(Name, Enumerable.Range(0, arity)
                    .Select(i => (TypeNode)new TypeNode.Tv("type", i)).ToArray());
        }
        internal void Append(BirFunctionDeclaration[] methods)
        {
            if (Type == null) File.Methods = Methods.Concat(methods).ToArray();
            else Type.Methods = Methods.Concat(methods).ToArray();
        }
    }

    readonly Dictionary<string, SourceSlots> sources = new(StringComparer.Ordinal);
    // Executable slots use the selected source types. The metadata writer
    // subsequently places nested classifiers under their ECMA owners; those
    // names are not references into the current lowering graph.
    readonly Dictionary<string, SourceDeclarationSignature> concrete = new(StringComparer.Ordinal);
    readonly List<Publication> publications = new();
    sealed record PropertyPlan(Owner Owner, TypeNode.Tv Value, BirFunctionDeclaration Get, BirFunctionDeclaration Set);
    readonly Dictionary<BirPropertyDeclaration, PropertyPlan> properties = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<BirFunctionDeclaration, string> visibleAccessorNames = new(ReferenceEqualityComparer.Instance);

    static bool SupportsOwnerScalars(BirClassDefinition type) =>
        type.Kind.OrDefault() == "class" && !type.Generated.OrDefault() && type.Vis.OrDefault() == "public"
        && type.TypeParams.OrEmpty().Length != 0 && type.CapturedTypeParams.OrEmpty().Length == 0
        && !type.Underlying.HasValue && type.KotlinSupertypesPre.OrDefault()?.NullableFrame?.RequiresMetadata != true;

    // Bind the same property association both here and at MethodSemantics finalization.
    // Select the erased names before the override binder sees them. Its exact selected
    // implementation edges turn a displaced implicit interface match into a MethodImpl.
    internal IReadOnlyDictionary<string, string> PlanPropertyCores(IEnumerable<BirFileDeclaration> roots,
        IReadOnlyDictionary<string, string> allocatedNames, IDictionary<string, string> overrideDisplacements,
        ReferenceMetadataIndex refs)
    {
        var names = allocatedNames.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        foreach (var owner in Owners(roots))
        {
            if (owner.Type is not BirClassDefinition type || !SupportsOwnerScalars(type)) continue;

            string Allocated(BirFunctionDeclaration method) => method.DeclarationId.OrDefault() is { } id
                ? names[id] : method.Name.OrDefault();
            var occupied = owner.Methods.Select(Allocated).Where(name => name != null).ToHashSet(StringComparer.Ordinal);
            foreach (var property in type.Properties.OrEmpty())
            {
                if (!property.KotlinAccessors.HasValue
                    || property.KotlinType.OrDefault() is not TypeNode.Tv { Scope: "type", DefinitelyNotNull: not true } value
                    || (uint)value.I >= (uint)type.TypeParams.Value.Length
                    || type.TypeParams.Value[value.I].SpecialConstraints.OrEmpty().Contains("allowsRefStruct")) continue;
                var (representable, get, set, _) = KotlinPropertyAccessors.AllocateProperty(property, owner.Methods);
                if (!representable || property.IndexParameters.OrEmpty().Length != 0
                    || (get?.RoundtripCallableVisibility.OrDefault() ?? get?.Vis.OrDefault()) != "public"
                    || !CanProject(get, false) || !CanProject(set, true)
                    || set != null && DeclarationIdentityBinding.PhysicalPropertyTypeSignature(get.Ret.Value, refs)
                        != DeclarationIdentityBinding.PhysicalPropertyTypeSignature(set.Params.Value[^1].Type.Value, refs)) continue;
                properties.Add(property, new(owner, value, get, set));
                Hide(get);
                if (set != null) Hide(set);
            }

            void Hide(BirFunctionDeclaration method)
            {
                var visible = Allocated(method);
                visibleAccessorNames.Add(method, visible);
                // A private setter is already uncallable, and may not have a source declaration key.
                if (method.Vis.OrDefault() == "private") return;
                var id = method.DeclarationId.Value;
                var stem = KotlinName(visible);
                var hidden = stem;
                for (var n = 1; !occupied.Add(hidden); n++) hidden = stem + "$" + n;
                names[id] = hidden;
                overrideDisplacements[id] = hidden;
            }
        }
        return names;
    }

    static bool CanProject(BirFunctionDeclaration method, bool setter) => method == null ||
        (!method.Static.OrDefault() && !method.Generated.OrDefault() && !method.Abstract.OrDefault()
         && !method.SourceCallableVirtual && !method.Override.OrDefault() && !method.HasNativeOverrideSlot
         && (method.DeclarationId.HasValue || method.Vis.OrDefault() == "private")
         && method.TypeParams.OrEmpty().Length == 0
         && method.Params.OrEmpty().Length == (setter ? 1 : 0)
         && (setter ? method.Params.Value[0].Type.OrDefault() : method.Ret.OrDefault())
            is TypeNode.Fqn { Name: "object" or "System.Object" });

    internal string PublicPropertyAccessorName(BirFunctionDeclaration method) => visibleAccessorNames.GetValueOrDefault(method);

    internal (BirFunctionDeclaration, BirFunctionDeclaration) Property(BirGraphValue declaration, BirPropertyDeclaration property,
        BirFunctionDeclaration get, BirFunctionDeclaration set, ReferenceMetadataIndex refs)
    {
        if (!properties.TryGetValue(property, out var plan)) return (get, set);
        var (owner, value, selectedGet, selectedSet) = plan;
        if (!ReferenceEquals(owner.Type, declaration) || !ReferenceEquals(selectedGet, get) || !ReferenceEquals(selectedSet, set))
            throw new InvalidOperationException("The selected Kotlin property accessors changed after allocating their CLR names");
        return (Entry(get, false), Entry(set, true));

        BirFunctionDeclaration Entry(BirFunctionDeclaration target, bool setter)
        {
            if (target == null) return null;
            var original = target.Params.OrEmpty();
            BirParameter[] parameters = setter ? [new BirParameter {
                Name = original[0].Name, Type = value, NullableFlags = original[0].NullableFlags,
                Attrs = SurfaceAttributes(original[0].Attrs) }] : [];
            var facade = Forward(owner, target, refs, false, [], [],
                original.Select(FunctionSignatureIdentity.SignatureType).ToArray(), target.Ret.Value, parameters,
                setter ? target.Ret.Value : value, [], setter ? [true] : [], !setter, []).Method;
            facade.SpecialName = true;
            bool Occupied(string name) => owner.Methods.Any(m => m.Name.OrDefault() == name)
                || publications.Any(p => p.Kotlin.Owner == owner && p.Facade.Name.OrDefault() == name);
            var visible = visibleAccessorNames[target];
            var name = visible;
            if (Occupied(name))
            {
                var stem = "dotkt$clr$" + visible;
                name = stem;
                for (var n = 1; Occupied(name); n++) name = stem + "$" + n;
            }
            facade.Name = name;
            publications.Add(new(new(owner, target, target.Name.Value), target.Name.Value, facade));
            return facade;
        }
    }

    static IEnumerable<Owner> Owners(IEnumerable<BirFileDeclaration> roots)
    {
        foreach (var file in roots)
        {
            yield return new(file, null);
            foreach (var type in file.Types.OrEmpty())
                yield return new(file, type);
        }
    }

    internal ClrGenericScalarFacades(IEnumerable<BirFileDeclaration> roots, SourceDeclarationSignatures signatures)
    {
        var ownersById = roots.SelectMany(file => file.Types.OrEmpty()).Where(type => type.Name.HasValue)
            .ToDictionary(type => type.Name.Value, StringComparer.Ordinal);
        bool IsExposed(IBirTypeDeclaration type)
        {
            while (type != null)
            {
                if ((type.RoundtripTypeFacts?.Visibility ?? type.Vis.OrDefault()) is not (null or "public" or "protected"))
                    return false;
                var enclosing = type.SemanticOwner.OrDefault() ?? type.NestedIn.OrDefault();
                if (enclosing == null) break;
                if (!ownersById.TryGetValue(enclosing, out type)) return false;
            }
            return true;
        }

        foreach (var owner in Owners(roots))
        foreach (var method in owner.Methods)
        {
            // The retained inherited declaration gets a MethodDef keyed by
            // its complete Kotlin lineage, not one arbitrary parent.
            if (method.FakeOverride.OrDefault() && method.Abstract.OrDefault() && !method.DeclarationId.HasValue
                && method.TypeParams.OrEmpty().Length > 0 && RoundtripMetadata.SelectedOverrideIds(method) is { Length: > 0 } lineage)
            {
                var types = method.Params.OrEmpty().Select(p => p.Type.Value).Append(method.Ret.Value).ToArray();
                var inheritedVectors = types.Select(DeclaredVector).ToArray();
                var inheritedArray = AdmitsOpenVectorFamily(types, inheritedVectors);
                if (inheritedArray || types.All(Scalar) && types.Any(t => t is TypeNode.Tv))
                    sources.Add(DeclarationIdentityBinding.InheritedProjectionId(owner.Name, lineage),
                        new(method.TypeParams.Value.Length, types[..^1].Select(VariableSlot).ToArray(),
                            VariableSlot(types[^1]), [], false, Inherited: true, OpenArray: inheritedArray,
                            SurfaceSignature: inheritedArray ? new SourceDeclarationSignature(types[..^1], types[^1]) : null,
                            Vectors: inheritedVectors));
                continue;
            }
            bool suspendInput = method.Mods.OrDefault()?.Suspend.OrDefault() == true;
            if (method.DeclarationId.OrDefault() is not string id
                || !signatures.TryGetValue(id, out var signature)) continue;
            if (suspendInput && IsExposed(owner.Type)) CaptureTaskInputs(id, method, signature);
            var slots = signature.Parameters.Append(signature.Return).ToArray();
            var parameters = method.TypeParams.OrEmpty();
            var vectors = slots.Select(DeclaredVector).ToArray();
            var vectorFamily = AdmitsOpenVectorFamily(slots, vectors);
            if (owner.Type is BirClassDefinition type && SupportsOwnerScalars(type) && !type.ClrClassAbi.OrDefault()
                && OrdinaryOwnerMethod(method) && method.SignatureOverrideDeclarations.OrEmpty().Length == 0
                && Eligible(owner, method, ordinaryOwner: true) && !method.CompanionReceiver.HasValue
                && method.SlotSourceOrigin?.Declaration is { } proof
                && parameters.All(p => p.SlotBinderOrigin != null && !p.Reified.OrDefault())
                // A method with its own scalar binders does not depend on
                // the owner's representation merely because it lives there.
                // Validate the method bounds on the projected rows in Create.
                && (parameters.Length != 0 || slots.Any(slot => slot is TypeNode.Tv { Scope: "type" }))
                && (vectorFamily || slots.All(slot => Scalar(slot) || slot is TypeNode.Tv { Scope: "type", DefinitelyNotNull: not true })))
            {
                sources.Add(id, new(parameters.Length, signature.Parameters.Select(VariableSlot).ToArray(),
                    VariableSlot(signature.Return), [], false, OwnerProof: proof,
                    SurfaceSignature: vectorFamily ? signature : null, OpenArray: vectorFamily, Vectors: vectors));
                continue;
            }
            if (!Eligible(owner, method, allowSuspend: parameters.Length == 0)) continue;
            if (parameters.Length == 0)
            {
                // A public method inside a hidden owner is not an export.
                // It must not cause publication of a new public delegate.
                if (!IsExposed(owner.Type)) continue;
                // A suspend declaration returns Task<R>. R is nested, not a
                // direct callback slot. Converting R would require mapping
                // the Task itself; never treat it as the operation it returns.
                if (suspendInput)
                {
                    if (Scalar(signature.Return) && signature.Parameters.Any(p => ClrMemberResolution.FunctionTypeOf(p) != null))
                        concrete.Add(id, signature);
                }
                else if (slots.Any(slot => NominalInput(slot)
                    || ClrMemberResolution.FunctionTypeOf(slot) != null)) concrete.Add(id, signature);
                continue;
            }
            // Scalar projection can change the visible slots. Reified methods
            // also need a CLR entry when their existing CLR signature can be
            // forwarded unchanged apart from the appended runtime evidence.
            var reified = Enumerable.Range(0, parameters.Length).Where(i => parameters[i].Reified.OrDefault()).ToArray();
            var nominalInputs = reified.Length == 0 && !VirtualSlot(method) && !method.CompanionReceiver.HasValue
                && parameters.Any(row => row.Constraints.OrEmpty().Length != 0 || row.SpecialConstraints.OrEmpty().Length != 0)
                && signature.Parameters.Any(NominalInput) && signature.Parameters.All(slot => Scalar(slot) || NominalInput(slot))
                && Scalar(signature.Return) ? signature.Parameters : null;
            var nativeSignature = !VirtualSlot(method) && !method.CompanionReceiver.HasValue
                && (slots.Any(ExternalConstruction) || vectors.Any(vector => vector != null)) ? signature : null;
            // A Kotlin open vector has a CLR value (System.Array) independent of
            // its component proof. Admit the family before lowering; Create
            // checks each physical slot before publishing a second entry.
            var openArray = reified.Length == 0 && !method.CompanionReceiver.HasValue
                && vectorFamily;
            if (!openArray && reified.Length == 0 && nominalInputs == null && nativeSignature == null
                && (!slots.All(Scalar) || VirtualSlot(method) && !slots.Any(slot => slot is TypeNode.Tv))) continue;
            sources.Add(id, new(parameters.Length, signature.Parameters.Select(VariableSlot).ToArray(),
                VariableSlot(signature.Return), reified, method.CompanionReceiver.HasValue, NominalInputs: nominalInputs,
                SurfaceSignature: openArray || reified.Length != 0 && IsExposed(owner.Type) ? signature : nativeSignature,
                OpenArray: openArray, Vectors: vectors));
        }
    }

    static TypeNode.Tv VariableSlot(TypeNode type) => type as TypeNode.Tv;

    static bool Scalar(TypeNode type) =>
        // Qualification constrains the value, not the explicit CLR type argument.
        // Create applies the same DisallowNull contract and check as for reified T.
        type is TypeNode.Tv { Scope: "method" } || ConcreteScalar(type);

    internal static bool ConcreteScalar(TypeNode type) => type switch {
        TypeNode.Fqn { Args: null or { Length: 0 } } => true,
        TypeNode.Nullable { Of: TypeNode.Fqn { Args: null or { Length: 0 } } } => true,
        TypeNode.Oblivious { Of: TypeNode.Fqn { Args: null or { Length: 0 } } } => true,
        _ => false,
    };

    static bool VirtualSlot(BirFunctionDeclaration method) =>
        !method.Static.OrDefault() && (method.SourceCallableVirtual || method.Override.OrDefault()
            || method.Abstract.OrDefault() || method.Virtual.OrDefault() || method.Overrides.OrEmpty().Length != 0);

    // The erased core may be CLI virtual solely to fill an existential slot.
    // That does not make its Kotlin declaration overridable. Check source
    // override identities at capture, before adding the existential edges.
    static bool OrdinaryOwnerMethod(BirFunctionDeclaration method) => !method.Static.OrDefault() && !method.KotlinStatic.OrDefault()
        && !method.SourceCallableVirtual && !method.Override.OrDefault() && !method.Abstract.OrDefault()
        && method.Mods.OrDefault()?.Open.OrDefault() != true && method.Overrides.OrEmpty().Length == 0
        && method.OwnerDependentSourceSlots is not { Count: > 0 } && method.ClrBaseImpls.OrEmpty().Length == 0;

    static bool ClosedCallbackMember(Owner owner, BirFunctionDeclaration method, SourceDeclarationSignature signature)
    {
        if (owner.Type is not BirClassDefinition type || !OrdinaryOwnerMethod(method)) return false;
        var slots = signature.Parameters.Append(signature.Return).ToArray();
        if (!slots.Any(slot => ClrMemberResolution.FunctionTypeOf(slot) != null)) return false;
        var closed = true;
        foreach (var slot in slots)
        {
            // A direct scalar next to a callback uses the original CLR
            // binder. Never read an owner variable inside the callback
            // as if it were an independent closed delegate component.
            if (slot is TypeNode.Tv { Scope: "type", DefinitelyNotNull: not true } scalar)
            {
                if (!SupportsOwnerScalars(type) || type.ClrClassAbi.OrDefault()
                    || method.SlotSourceOrigin?.Declaration is not { } origin
                    || !origin.Preserves(scalar, type.TypeParams.Value, [])
                    || type.TypeParams.Value[scalar.I].SpecialConstraints.OrEmpty().Contains("allowsRefStruct")) return false;
                continue;
            }
            BirGraphNameFields.VisitTypeNodes(slot, type => closed &= type is not TypeNode.Tv);
        }
        return closed;
    }

    static bool Eligible(Owner owner, BirFunctionDeclaration method, bool allowSuspend = false, bool ordinaryOwner = false) =>
        ((method.RoundtripCallableVisibility.OrDefault() ?? method.Vis.OrDefault()) switch {
            "public" => true,
            "protected" => !ordinaryOwner && VirtualSlot(method),
            null => owner.Type is BirInterfaceDefinition,
            _ => false,
        })
        && !method.Generated.OrDefault()
        && (ordinaryOwner || !VirtualSlot(method) || method.TypeParams.OrEmpty().Length > 0)
        && !method.RequiresClrOverride.OrDefault() && !method.HasNativeOverrideSlot && !method.Extern.OrDefault()
        && !method._physicalDeclarationSignature.OrDefault() && !method.FakeOverride.OrDefault()
        && (allowSuspend || method.Mods.OrDefault()?.Suspend.OrDefault() != true)
        && method.Mods.OrDefault()?.External.OrDefault() != true
        // @IntroducedAt wrappers are binary declarations with their own
        // selected targets. Project them just like the original signature.
        && !method.PropertyName.HasValue && !method.SpecialName.OrDefault();

    internal (int Arity, int Count)? SurfaceShape(string id) =>
        sources.TryGetValue(id, out var slots) ? (slots.Arity, slots.Parameters.Length)
        : concrete.TryGetValue(id, out var signature) ? (0, signature.Parameters.Count) : null;

    internal static string KotlinName(string name) => "dotkt$kotlin$" + name;
    internal static string BaseName(string name) => "dotkt$base$" + name;

    internal IReadOnlyDictionary<string, string> Plan(IEnumerable<BirFileDeclaration> roots,
        IReadOnlyDictionary<string, string> allocatedNames, IDictionary<string, string> overrideDisplacements,
        ReferenceMetadataIndex refs, bool referenceBuild, GenericRepresentationPolicy values, Func<TypeNode> runtimeKType,
        IReadOnlyList<CompanionExtensionBinding.StaticMethodPair> staticExtensions,
        BirTypeLowering.PhysicalTypeContext surfaceTypes,
        Func<TypeNode, TypeNode, TypeNode> projectNominal,
        PhysicalDelegateDeclarations declarations, Func<string, string> allocateTypeName,
        Action<BirFileDeclaration, BirClassDefinition> publishAdapter)
    {
        if (sources.Count == 0 && concrete.Count == 0 && staticExtensions.Count == 0) return allocatedNames;
        var methods = (from owner in Owners(roots)
            where owner.Name != null
            from method in owner.Methods
            select new SelectedMethod(owner, method, method.DeclarationId.OrDefault() is { } id
                ? allocatedNames[id] : method.Name.OrDefault())).ToArray();
        var companionSignatures = CompanionSignatures(methods, staticExtensions);
        // Signature-only declarations have no executable witness demand.
        // Pair each with its actual implementation, even if no separate CLR
        // projection is possible. An accepted facade replaces this signature.
        foreach (var selected in methods)
            if (selected.Method.NullableWitnessIndices.OrEmpty().Length != 0
                && selected.Method.DeclarationId.OrDefault() is { } id
                && companionSignatures.TryGetValue(id, out var witnessPair) && witnessPair.Wrapper == null)
                ApplyCompanionSignature(witnessPair.Marker.Method, selected.Method);
        var usesMaterialSlot = MaterialSlots(methods, roots, refs, values);
        var hierarchy = new Lazy<IReadOnlyDictionary<string, SupertypeGraph.Def>>(() => SupertypeGraph.CollectSource(roots));
        bool Proves(TypeNode source, TypeNode target) => ProjectedConstructorPlan.Proves(source, target, hierarchy.Value, refs);
        var candidates = new List<Candidate>();
        foreach (var selected in methods)
        {
            if (selected.Method.DeclarationId.OrDefault() is not { } id) continue;
            sources.TryGetValue(id, out var source);
            var ownerScalar = source?.OwnerProof != null;
            var genericOwner = selected.Owner.Type is { } type && TypeParameterFrame.Count(type) != 0;
            if (projectNominal != null && concrete.TryGetValue(id, out var signature)
                && !companionSignatures.ContainsKey(id)
                && ForConcrete(selected, signature, surfaceTypes, projectNominal, declarations, allocateTypeName, genericOwner) is { } entry)
            {
                entry.Method.Name = selected.Name;
                candidates.Add(new(selected, entry, null));
                continue;
            }
            if (source == null || (ownerScalar ? projectNominal == null : genericOwner && !VirtualSlot(selected.Method))) continue;
            if (!ownerScalar && VirtualSlot(selected.Method) && usesMaterialSlot(id)) continue;
            var companion = companionSignatures.GetValueOrDefault(id);
            if (source.CompanionExtension && companion == null) continue;
            if (companion?.Wrapper is { } wrapper && wrapper.Name != companion.Marker.Name) continue;
            var surfaceName = companion?.Marker.Name ?? selected.Name;
            var draft = Create(selected.Owner, selected.Method, source, refs, referenceBuild, runtimeKType,
                surfaceTypes, projectNominal, Proves);
            if (draft == null) continue;
            draft.Method.Name = surfaceName;
            candidates.Add(new(selected, draft, companion, ownerScalar,
                companion?.Wrapper == null ? null : RebaseCompanionWrapper(companion, selected, draft),
                Dispatch: !ownerScalar && VirtualSlot(selected.Method)));
        }
        if (candidates.Count == 0) return allocatedNames;

        // Reserve the allocated C# signature (not return type or modifiers)
        // in every destination. File facade pieces can share a CLR TypeDef.
        // An optional forwarding entry cannot displace a CLR override
        // obligation. Never break ties by declaration or enumeration order.
        var proposed = candidates.SelectMany(candidate => Destinations(candidate).Select(destination =>
            (Key: Key(destination.Owner, destination.Shape, destination.Shape.Name.Value, refs), Candidate: candidate)))
            .ToLookup(pair => pair.Key, pair => pair.Candidate);
        var destinationNames = proposed.Select(group => group.Key.Owner).ToHashSet(StringComparer.Ordinal);
        var occupied = methods.Where(row => destinationNames.Contains(row.Owner.Name))
            .ToLookup(row => Key(row.Owner, row.Method, row.Name, refs));
        var renamed = allocatedNames.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        // C# does not call these renamed bodies. Reserve their actual CLI
        // signatures so adding a distinguishable body never renames its sibling.
        var coreKeys = occupied.SelectMany(group => group)
            .Select(row => Key(row.Owner, row.Method, row.Name, refs, physical: true))
            .Concat(candidates.SelectMany(candidate => Destinations(candidate).Select(destination =>
                Key(destination.Owner, destination.Shape, destination.Shape.Name.Value, refs, physical: true))))
            .ToHashSet();
        foreach (var candidate in candidates)
        {
            var facade = candidate.Facade.Method;
            if (Destinations(candidate).Any(destination => {
                var signature = Key(destination.Owner, destination.Shape, destination.Shape.Name.Value, refs);
                var contenders = proposed[signature];
                bool Occupies(SelectedMethod row)
                {
                    if (ReferenceEquals(row, candidate.Marker) || ReferenceEquals(row, candidate.Companion?.Wrapper)
                        || candidate.WrapperFacade == null && ReferenceEquals(row, candidate.Kotlin)) return false;
                    // A private method does not compete for external overload
                    // resolution. It only reserves its exact CLI signature.
                    if (row.Method.Vis.OrDefault() != "private") return true;
                    if (CallSignature(row.Method, refs, physical: true) != CallSignature(destination.Shape, refs, physical: true))
                        return false;
                    if (candidate.Dispatch && row.Method.ExplicitClrName.HasValue)
                        throw new InvalidOperationException($"bir2cir: private @ClrName conflicts with the public virtual entry '{signature.Owner}.{signature.Name}'");
                    return true;
                }
                return contenders.Any(other => !ReferenceEquals(other, candidate) && (!candidate.Dispatch || other.Dispatch)
                        && !IndependentEntries(candidate, other, refs))
                    || occupied[signature].Any(Occupies);
            })) continue;
            var selected = candidate.Kotlin;
            if (candidate.WrapperFacade is { } wrapper)
            {
                PublishCompanionWrapper(candidate.Companion, facade, wrapper);
                PublishCallbacks(candidate);
                continue;
            }
            var stem = KotlinName(selected.Name);
            var kotlinName = stem;
            for (var suffix = 1; !coreKeys.Add(Key(selected.Owner, selected.Method, kotlinName, refs, physical: true)); suffix++)
                kotlinName = stem + "$" + suffix;
            renamed[selected.Method.DeclarationId.Value] = kotlinName;
            // An ordinary member can also implicitly implement the erased
            // existential slot. Its CLR facade does not replace that edge.
            if (candidate.OwnerScalar || !candidate.Dispatch && selected.Method.ExistentialCallable == ExistentialCallableRole.DirectImplementation)
                overrideDisplacements[selected.Method.DeclarationId.Value] = kotlinName;
            switch (candidate.Facade.Forwarder)
            {
                case BirCallStatic call: call.Method = kotlinName; break;
                case BirCallInstance call: call.Method = kotlinName; break;
            }
            if (candidate.Dispatch)
            {
                // The selected implementation may also own an implicit
                // projected slot on the class's existential interface.
                overrideDisplacements[selected.Method.DeclarationId.Value] = kotlinName;
                var bodyStem = BaseName(selected.Name);
                var bodyName = bodyStem;
                for (var suffix = 1; !coreKeys.Add(Key(selected.Owner, selected.Method, bodyName, refs, physical: true)); suffix++)
                    bodyName = bodyStem + "$" + suffix;
                ProjectVirtual(selected, candidate.Facade, kotlinName, bodyName, refs, referenceBuild);
            }
            if (candidate.Facade.ArrayFrame is { } frame)
                BindArrayArguments(selected, kotlinName, candidate.Facade, frame, refs, helper => {
                    var prefix = "dotkt$array$" + selected.Name;
                    var next = prefix;
                    for (var suffix = 1; !coreKeys.Add(Key(selected.Owner, helper, next, refs, physical: true)); suffix++)
                        next = prefix + "$" + suffix;
                    return next;
                });
            if (candidate.Marker != null) ApplyCompanionSignature(candidate.Marker.Method, facade);
            PublishCallbacks(candidate);
            publications.Add(new(selected, kotlinName, facade, PublicMethod: true, NominalView: candidate.Facade.NominalView));
        }
        return renamed;

        void PublishCallbacks(Candidate candidate)
        {
            // Only a winning CLR signature publishes its delegate and conversion code.
            foreach (var callback in candidate.Facade.WideAdapters ?? [])
            {
                declarations.PublishWide(candidate.Kotlin.Owner.File, callback.Wide);
                if (callback.Adapter?.Definition is { } adapter) publishAdapter(candidate.Kotlin.Owner.File, adapter);
            }
        }
    }

    static IEnumerable<(Owner Owner, BirFunctionDeclaration Shape)> Destinations(Candidate candidate)
    {
        yield return candidate.WrapperFacade == null ? (candidate.Kotlin.Owner, candidate.Facade.Method)
            : (candidate.Companion.Wrapper.Owner, candidate.WrapperFacade);
        if (candidate.Marker != null) yield return (candidate.Marker.Owner, candidate.Facade.Method);
    }

    static (string Owner, string Name, string Signature) Key(Owner owner, BirFunctionDeclaration method, string name,
        ReferenceMetadataIndex refs, bool physical = false) =>
            (owner.Name, name, CallSignature(method, refs, physical));

    internal static string CallSignature(BirFunctionDeclaration method, ReferenceMetadataIndex refs, bool physical = false) =>
        DeclarationIdentityBinding.PhysicalSignature(method.TypeParams.OrEmpty().Length,
                method.Params.OrEmpty().Select(parameter => physical
                    ? FunctionSignatureIdentity.SignatureType(parameter) : SignatureValueTypes.Of(parameter.Type.OrDefault())),
                physical ? method.Ret.OrDefault() : null, refs);

    // C# filters generic candidates whose CLR constraints the supplied arguments
    // do not satisfy. Optional modifiers distinguish the emitted MethodDefs,
    // not their applicability. If both bounds apply, leave the C# call ambiguous
    // instead of giving either candidate a modifier-count advantage.
    static bool IndependentEntries(Candidate first, Candidate second, ReferenceMetadataIndex refs)
    {
        if (first.Marker != null || second.Marker != null) return false;
        var left = first.Facade.Method;
        var right = second.Facade.Method;
        // Distinct virtual return types are separate CLI slots even if the
        // source language cannot overload on the result. Removing either
        // surface would expose its Kotlin-only abstract obligation instead.
        if (first.Dispatch || second.Dispatch)
            return first.Dispatch && second.Dispatch &&
                DeclarationIdentityBinding.PhysicalTypeSignature(SignatureValueTypes.Of(left.Ret.Value), refs) !=
                DeclarationIdentityBinding.PhysicalTypeSignature(SignatureValueTypes.Of(right.Ret.Value), refs);
        string Physical(TypeNode type) => DeclarationIdentityBinding.PhysicalTypeSignature(type, refs);
        static int Modifiers(TypeNode type) => type is TypeNode.Mod mod ? 1 + Modifiers(mod.Of) : 0;
        var leftParameters = left.Params.Value.Select(p => p.Type.Value).ToArray();
        var rightParameters = right.Params.Value.Select(p => p.Type.Value).ToArray();
        var count = leftParameters.Sum(Modifiers);
        return count != 0 && count == rightParameters.Sum(Modifiers)
            && !leftParameters.Select(Physical).SequenceEqual(rightParameters.Select(Physical))
            && left.TypeParams.OrEmpty().Zip(right.TypeParams.OrEmpty()).Any(pair =>
                !pair.First.Constraints.OrEmpty().Select(Physical).ToHashSet(StringComparer.Ordinal)
                    .SetEquals(pair.Second.Constraints.OrEmpty().Select(Physical)));
    }

    internal void Publish(Action<BirFileDeclaration, IBirTypeDeclaration, IReadOnlyList<BirFunctionDeclaration>> admit,
        Action<IBirTypeDeclaration, BirFunctionDeclaration, BirFunctionDeclaration, bool> publicMethod = null)
    {
        foreach (var batch in publications.GroupBy(item => item.Kotlin.Owner))
        {
            var owner = batch.Key;
            if (owner.Type != null && !owner.File.Types.OrEmpty().Any(type => ReferenceEquals(type, owner.Type)) ||
                batch.Any(item => item.Kotlin.Method.Name.OrDefault() != item.KotlinName ||
                    !owner.Methods.Any(method => ReferenceEquals(method, item.Kotlin.Method))))
                throw new InvalidOperationException("The selected Kotlin method did not retain its allocated facade owner and name");
            var added = batch.Select(item => item.Facade).ToArray();
            owner.Append(added);
            admit(owner.File, owner.Type, added);
            foreach (var publication in batch)
                if (publication.PublicMethod) publicMethod?.Invoke(owner.Type, publication.Kotlin.Method, publication.Facade, publication.NominalView);
        }
        publications.Clear();
    }

    // Preserve the public CLR contract (including Conditional and caller
    // information). Kotlin default expressions belong only to the linked
    // Kotlin declaration; the separate Param constant is a CLR contract.
    internal static OptionalField<BirAttribute[]> SurfaceAttributes(OptionalField<BirAttribute[]> attrs)
    {
        if (!attrs.HasValue) return default;
        return attrs.Value.Where(a => !DefaultBirCarrier.IsDefault(a))
            .Select(a => (BirAttribute)a.DeepClone()).ToArray();
    }

    internal static void AppendSplitExactCalls(BirFileDeclaration file, IBirTypeDeclaration declaration,
        List<BirFunctionDeclaration> methods,
        IReadOnlyList<(BirFunctionDeclaration Exact, BirFunctionDeclaration TaskCaller)> exactEntries,
        ReferenceMetadataIndex refs, bool referenceBuild, Func<TypeNode, TypeNode, bool> proves,
        Action<BirFunctionDeclaration, BirFunctionDeclaration, bool> planOrdinaryOverride)
    {
        var owner = new Owner(file, declaration);
        var candidates = new List<(BirFunctionDeclaration Method, BirFunctionDeclaration VirtualSource)>();
        foreach (var (exact, taskCaller) in exactEntries)
        {
            // A Task caller is one-way. The core, not this optional overload,
            // carries the virtual obligation even if another member owns the signature.
            if (taskCaller != null)
            {
                candidates.Add((taskCaller, null));
                continue;
            }
            var visibility = exact.RoundtripCallableVisibility.OrDefault() ?? exact.Vis.OrDefault();
            if (visibility is not ("public" or "protected") && (visibility != null || declaration is not BirInterfaceDefinition)) continue;
            if (exact.RoundtripDeclarationIdentity.OrDefault() is not { } identity
                || identity.NullableRepresentationFrame.OrDefault() is not { } frame || !frame.Companions.Any()
                || identity.DeclarationSemanticSignature.OrDefault() is not { } signature
                || identity.SemanticReifiedIndices.OrEmpty().Length != 0
                || exact.OwnerDependentSourceSlots is { Count: > 0 }) continue;
            // An independent scalar signature is valid on the unchanged
            // owner frame, whether or not that frame has generic rows.
            var slots = signature.Parameters.Append(signature.Return).ToArray();
            if (!slots.All(Scalar)) continue;
            var source = new SourceSlots(frame.SourceArity, signature.Parameters.Select(VariableSlot).ToArray(),
                VariableSlot(signature.Return), [], false);
            if (Create(owner, exact, source, refs, referenceBuild, null, null, null, proves, exactSplitCall: true) is { } draft)
            {
                draft.Method.Vis = visibility ?? "public";
                draft.Method.Abstract = false;
                draft.Method.Virtual = false;
                candidates.Add((draft.Method, exact));
            }
        }

        // Keep the existing exact and projected entries and their names. Only
        // a unique, unoccupied C# signature can add a one-way overload.
        if (candidates.Count == 0) return;
        var occupied = methods.Select(method => Key(owner, method, method.Name.OrDefault(), refs)).ToHashSet();
        foreach (var group in candidates.GroupBy(c => Key(owner, c.Method, c.Method.Name.Value, refs)))
        {
            if (occupied.Contains(group.Key) || group.Count() != 1)
            {
                foreach (var blocked in group)
                    if (blocked.VirtualSource != null) planOrdinaryOverride(blocked.VirtualSource, blocked.Method, false);
                continue;
            }
            var (method, exact) = group.Single();
            methods.Add(method);
            if (exact != null) planOrdinaryOverride(exact, method, true);
        }
    }

    internal static IBirStatement[] ForwardOrdinarySlot(BirFileDeclaration file, IBirTypeDeclaration type,
        BirFunctionDeclaration surface, BirFunctionDeclaration target, TypeNode[] arguments, ReferenceMetadataIndex refs,
        bool dispatch = false)
    {
        var parameters = surface.Params.Value;
        TypeNode Close(TypeNode type) => FBoundStarProjectionErasure.SubstituteDeclarationTypeArguments(type, [], arguments);
        var forward = Forward(new Owner(file, type), target, refs, false, surface.TypeParams.Value, arguments,
            target.Params.Value.Select(p => Close(FunctionSignatureIdentity.SignatureType(p))).ToArray(),
            Close(target.Ret.Value), parameters, surface.Ret.Value, [],
            parameters.Select(p => SignatureValueTypes.Of(p.Type.Value) is TypeNode.Tv).ToArray(),
            SignatureValueTypes.Of(surface.Ret.Value) is TypeNode.Tv, []);
        if (dispatch && forward.Forwarder is BirCallInstance call) call.Virtual = true;
        return forward.Method.Body.Value;
    }

    static FacadeDraft Create(Owner owner, BirFunctionDeclaration target, SourceSlots source,
        ReferenceMetadataIndex refs, bool referenceBuild, Func<TypeNode> runtimeKType,
        BirTypeLowering.PhysicalTypeContext surfaceTypes, Func<TypeNode, TypeNode, TypeNode> projectNominal,
        Func<TypeNode, TypeNode, bool> proves, bool exactSplitCall = false)
    {
        var ownerProof = source.OwnerProof;
        var identity = exactSplitCall ? target.RoundtripDeclarationIdentity.Value : null;
        var frame = (identity == null ? target.NullableRepresentationFrame : identity.NullableRepresentationFrame).OrDefault() ??
            (source.Reified.Length == 0 && ownerProof == null && source.NominalInputs == null
                ? null : new NullableRepresentationFrame(source.Arity, []));
        var witnesses = identity == null ? target.NullableWitnessIndices : identity.NullableWitnessIndices;
        var sourceBounds = exactSplitCall ? target.RoundtripMethodBounds : target.MethodTypeParameterBoundsPre;
        var originalParameters = target.Params.OrEmpty();
        var targetRows = target.TypeParams.OrEmpty();
        var dispatch = ownerProof == null && VirtualSlot(target);
        var vectors = (source.Vectors ?? []).OfType<OpenVector>().ToLookup(vector => vector.Element.I);
        // Reification supplies a CLR argument, not its nullable component.
        // Derive the latter through the existing array forwarding helpers.
        var reifiedNullable = source.Reified.Where(index => vectors[index].Any(vector => vector.NullableElement)).ToHashSet();
        var arrayForwarding = source.OpenArray || reifiedNullable.Count != 0;
        bool CanForward(NullableRepresentationFrame.Slot slot)
        {
            var index = slot.SourceIndex;
            bool OrdinaryVector() => source.SurfaceSignature != null && !dispatch
                && vectors[index].Any(vector => vector.TypedInput);
            return slot.Representation switch {
                NullableRepresentationFrame.Role.Storage => true,
                NullableRepresentationFrame.Role.Nullable or NullableRepresentationFrame.Role.NullableElement =>
                    source.OpenArray || reifiedNullable.Contains(index),
                // A declared qualified vector can consume the CLR caller's
                // explicit argument even when the public slot is wide.
                NullableRepresentationFrame.Role.NonNullElement => source.Reified.Contains(index) || OrdinaryVector()
                    || vectors[index].Any(vector => !vector.NullableElement && vector.Element.DefinitelyNotNull == true),
                NullableRepresentationFrame.Role.Element => source.OpenArray || source.Reified.Contains(index) || OrdinaryVector(),
                NullableRepresentationFrame.Role.NonNull => source.Reified.Contains(index) || OrdinaryVector(),
                _ => false,
            };
        }
        if ((!source.Inherited && !Eligible(owner, target, ordinaryOwner: ownerProof != null))
            || !witnesses.OrEmpty().SequenceEqual(source.Reified)
            || frame == null || frame.SourceArity != source.Arity || frame.PhysicalArity != targetRows.Length
            || frame.Companions.Any(slot => !CanForward(slot))
            || originalParameters.Length != source.Parameters.Length + source.Reified.Length || !target.Ret.HasValue) return null;
        if (!frame.Companions.Any() && source.NominalInputs == null && source.Reified.Length == 0
            && source.Return == null && source.Parameters.All(slot => slot == null)) return null;

        if (ownerProof != null)
        {
            if (owner.Type is not BirClassDefinition type || !SupportsOwnerScalars(type) || type.ClrClassAbi.OrDefault()
                || !OrdinaryOwnerMethod(target) || !ReferenceEquals(ownerProof, target.SlotSourceOrigin?.Declaration)) return null;
            // Owner variables stay in the unchanged TypeDef frame; only the
            // ordinary method rows become generic arguments of the facade.
            var ownerRows = type.TypeParams.Value;
            var ordinaryRows = Enumerable.Range(0, frame.SourceArity).Select(i => targetRows[frame.SourcePosition(i)]).ToArray();
            if (!ownerProof.OwnerFrame.SequenceEqual(ownerRows.Select(row => row.SlotBinderOrigin))
                || !ownerProof.MethodFrame.SequenceEqual(ordinaryRows.Select(row => row.SlotBinderOrigin))) return null;
            foreach (var slot in source.Parameters.Append(source.Return).OfType<TypeNode.Tv>())
                if (!ownerProof.Preserves(slot, ownerRows, ordinaryRows) || slot.Scope == "type"
                    && ownerRows[slot.I].SpecialConstraints.OrEmpty().Contains("allowsRefStruct")) return null;
        }

        static TypeNode Variable(int index) => new TypeNode.Tv("method", index);
        // Owner and method variables have independent coordinates. Closing a
        // method cannot rebind an occurrence of its declaring type's binder.
        TypeNode SurfaceVariable(TypeNode.Tv slot) => slot.Scope == "type"
            ? new TypeNode.Tv("type", NullableRepresentationViews.TypeFacts((BirGraphValue)owner.Type)?.NullableFrame?.SourcePosition(slot.I) ?? slot.I)
            : Variable(slot.I);
        var arguments = Enumerable.Range(0, frame.PhysicalArity).Select(i => Variable(frame.PhysicalSlot(i).SourceIndex)).ToArray();
        TypeNode InFacade(TypeNode type) => FBoundStarProjectionErasure.SubstituteDeclarationTypeArguments(type, [], arguments);

        // Copy the ordinary row's actual CLI contract after rebasing it. A
        // companion must not ask for a stronger proof than that row provides.
        // The physical T : nullable-T proof belongs to the forwarding call,
        // not to the source constraint list. Never drop an authored constraint.
        IEnumerable<TypeNode> PublicBounds(int position)
        {
            var slot = frame.PhysicalSlot(position);
            return targetRows[position].Constraints.OrEmpty().Where(bound =>
                !(arrayForwarding && slot.Representation == NullableRepresentationFrame.Role.Ordinary
                    && bound is TypeNode.Tv { Scope: "method" } variable
                    && frame.PhysicalSlot(variable.I) == new NullableRepresentationFrame.Slot(slot.SourceIndex, NullableRepresentationFrame.Role.Nullable)));
        }
        string BoundKey(TypeNode type) => DeclarationIdentityBinding.PhysicalTypeSignature(type, refs);
        var rows = new BirTypeParameter[source.Arity];
        var checks = new List<IBirStatement>();
        for (var i = 0; i < rows.Length; i++)
        {
            var ordinary = targetRows[frame.SourcePosition(i)];
            if (ordinary.SpecialConstraints.OrEmpty().Contains("allowsRefStruct")) return null;
            var constraints = PublicBounds(frame.SourcePosition(i)).Select(InFacade).ToList();
            if (constraints.Any(c => c == Variable(i))) return null;
            var special = ordinary.SpecialConstraints;
            var nonNullable = false;
            foreach (var bound in sourceBounds.OrDefault()?.DeclarationBounds.GetValueOrDefault(i) ?? [])
            {
                if (bound is TypeNode.Fqn { Name: "kotlin.Any", Args: null } any && BirTypeLowering.UsesCompilerVocabulary(any))
                {
                    // Kotlin Any admits value types. Its CLR contract is
                    // notnull, not a reference type constraint.
                    nonNullable = true;
                }
                else if (bound is TypeNode.Fqn { Name: "kotlin.Enum", Args: [TypeNode.Tv { Scope: "method" } self] } enumeration
                    && self.I == i && BirTypeLowering.UsesCompilerVocabulary(enumeration))
                {
                    // Only real CLR enums satisfy this .NET entry. Kotlin's
                    // class-based enums retain their separate Kotlin entry.
                    if (ordinary.SpecialConstraints.OrEmpty().Contains("class")) return null;
                    constraints.Add(refs.PlatformTypeNode("System.Enum"));
                    special = ordinary.SpecialConstraints.OrEmpty().Union(["struct", "new"]).ToArray();
                }
                else if (bound is TypeNode.Fqn { Args.Length: 1 } comparable
                    && refs.SameNominalTypeDefinition(refs.CompilerRuntimeDeclaration("kotlin.Comparable"), comparable))
                {
                    // The Kotlin bound has several runtime implementations,
                    // including enums. C# opts into its exact generic CLR face;
                    // only a direct binder projects without a construction frame.
                    if (comparable.Args[0] is not TypeNode.Tv { Scope: "method", DefinitelyNotNull: not true } compared
                        || compared.I < 0 || compared.I >= source.Arity) return null;
                    constraints.Add(refs.PlatformTypeNode("System.IComparable`1", [Variable(compared.I)]));
                }
                else if (!constraints.Any(physical => MatchesSourceBound(bound, physical, refs)))
                {
                    // A closed, erased Kotlin classifier can have a declared
                    // type predicate but no equivalent CLI constraint. Test
                    // the actual argument before entering the Kotlin body.
                    if (!source.Reified.Contains(i) || bound is not TypeNode.Fqn { Args: null or [] } erased
                        || refs.SelectedValueRepresentation(erased) is not { ComponentClassifier.Length: > 0 } binding)
                        return null;
                    nonNullable = true;
                    if (!referenceBuild) checks.Add(CheckBound(Variable(i), binding.ComponentClassifier, erased.Name, refs));
                }
            }
            rows[i] = new BirTypeParameter { Name = ordinary.Name, Constraints = constraints.DistinctBy(BoundKey).ToArray(),
                SpecialConstraints = special, Attrs = SurfaceAttributes(ordinary.Attrs) };
            // The file/class's normal NullableContext(1) is a notnull
            // constraint on an unannotated binder in C#. A Kotlin binder with
            // no bounds permits nullable type arguments; match Roslyn's NRT row.
            if (!nonNullable && constraints.Count == 0 && special.OrEmpty().Length == 0)
                rows[i].Attrs = rows[i].Attrs.OrEmpty().Append(RoundtripMetadata.NullableAttribute(new[] { 2 })).ToArray();
        }
        for (var i = 0; i < targetRows.Length; i++)
        {
            var proved = rows[frame.PhysicalSlot(i).SourceIndex];
            if (targetRows[i].SpecialConstraints.OrEmpty().Except(proved.SpecialConstraints.OrEmpty()).Any()
                || PublicBounds(i).Select(InFacade).Any(required =>
                    !proved.Constraints.OrEmpty().Any(bound => BoundKey(bound) == BoundKey(required) || proves(bound, required)))) return null;
        }

        // Virtual dispatch also calls the CLR slot from the Kotlin entry.
        // A bound valid only in the CLR-to-Kotlin direction (e.g. an enum
        // or IComparable<T> projection) cannot be imposed on that slot.
        if (ownerProof == null && !exactSplitCall && VirtualSlot(target))
            for (var i = 0; i < rows.Length; i++)
            {
                var ordinary = targetRows[frame.SourcePosition(i)];
                if (rows[i].SpecialConstraints.OrEmpty().Except(ordinary.SpecialConstraints.OrEmpty()).Any()
                    || rows[i].Constraints.OrEmpty().Select(BoundKey)
                        .Except(PublicBounds(frame.SourcePosition(i)).Select(InFacade).Select(BoundKey)).Any()) return null;
            }

        // Both the surface and the forwarding call live in the facade's
        // frame. Only the selected MethodDef owns the uninstantiated rows.
        var targetReturn = InFacade(target.Ret.Value);
        var targetSignature = originalParameters.Select(p => InFacade(FunctionSignatureIdentity.SignatureType(p))).ToArray();
        var projected = new SurfaceSlot[source.Parameters.Length];
        SurfaceSlot projectedResult = null;
        if (source.SurfaceSignature is { } signature)
        {
            SurfaceSlot Slot(TypeNode logical, TypeNode physical, OpenVector vector, bool export)
            {
                var carrier = SignatureValueTypes.Of(physical);
                if (vector != null && refs.IsArrayStorageType(carrier))
                {
                    if (dispatch && (export || !vector.CanUseTypedVirtualInput)) return null;
                    return vector.CanUseTypedSurface(export)
                        ? new SurfaceSlot(vector.Close(SurfaceVariable(vector.Element)), AnnotationSource: vector.Annotation)
                        : new SurfaceSlot(carrier, AnnotationSource: AnnotateVectorCarrier(logical, carrier));
                }
                // Only closed callback slots cross this facade. The method's CLR
                // type arguments supply its evidence, not a new delegate frame.
                return !dispatch && source.Reified.Length != 0 && ClrMemberResolution.FunctionTypeOf(logical) is { } function
                    && function.DelegateParams.Append(function.Ret).All(ConcreteScalar)
                    ? ProjectCallback(logical, physical, surfaceTypes, export) : null;
            }
            for (var i = 0; i < projected.Length; i++)
                projected[i] = Slot(signature.Parameters[i], targetSignature[i], source.Vectors[i], false);
            projectedResult = Slot(signature.Return, targetReturn, source.Vectors[^1], true);
        }
        var nominal = new TypeNode[source.Parameters.Length];
        if (source.NominalInputs is { } inputs)
        {
            // A nominal input proves CLR-to-Kotlin forwarding only.
            if (projectNominal == null || VirtualSlot(target)) return null;
            for (var i = 0; i < nominal.Length; i++)
                if (NominalInput(inputs[i]) && (nominal[i] = projectNominal(inputs[i], targetSignature[i])) == null)
                    return null;
        }
        var native = dispatch ? null : source.SurfaceSignature;
        if (projectedResult == null && !Adaptable(source.Return, targetReturn, native?.Return)
            || source.Parameters.Where((slot, i) => projected[i] == null && nominal[i] == null
                && !Adaptable(slot, targetSignature[i], native?.Parameters[i])).Any()) return null;
        bool Adaptable(TypeNode.Tv slot, TypeNode physical, TypeNode logical) => slot != null
            ? SignatureValueTypes.Of(physical) is TypeNode.Fqn { Name: "object" or "System.Object" } erased
                && (ownerProof == null && !exactSplitCall || erased is { LocalDefinition: not true, ProducerRelative: not true }
                    && FBoundStarProjectionErasure.IsReferenceRoot(erased, refs, physicalTypes: true))
            : ConcreteScalar(SignatureValueTypes.Of(physical))
                || ClosedArraySlot(physical)
                || ExactExternalConstruction(logical, physical, refs)
                || source.Reified.Length != 0 && frame.Companions.All(slot => slot.Representation is NullableRepresentationFrame.Role.NonNull or NullableRepresentationFrame.Role.Element)
                    && SignatureValueTypes.Of(physical) is TypeNode.Fqn or TypeNode.Fn;

        var parameters = originalParameters.Take(source.Parameters.Length).Select((p, i) =>
        {
            var slot = source.Parameters[i];
            var type = projected[i]?.Type ?? nominal[i] ?? (slot != null ? SurfaceVariable(slot) : SignatureValueTypes.Of(targetSignature[i]));
            if (slot is { Scope: "method" } && !VirtualSlot(target) && target.DeclarationSignatureAllocation.OrDefault())
                type = CopyOptionalModifiers(DeclarationSignatureIdentity.WithIdentityModifiers(targetSignature[i], type), type);
            return SurfaceParameter(p, type);
        }).ToArray();
        // Rebase only the marker arguments from the source's physical frame.
        // The value type already belongs to the ordinary CLR frame.
        TypeNode CopyOptionalModifiers(TypeNode signature, TypeNode value) => signature switch {
            TypeNode.Mod { Req: false } mod => new TypeNode.Mod(false, InFacade(mod.M), CopyOptionalModifiers(mod.Of, value)),
            TypeNode.Mod mod => CopyOptionalModifiers(mod.Of, value),
            _ => value,
        };
        for (var i = 0; i < parameters.Length; i++)
        {
            if (source.Parameters[i] is not { DefinitelyNotNull: true }) continue;
            // T & Any restricts this value, not the caller's choice of T.
            RequireNonNull(parameters[i], checks, refs, referenceBuild);
        }
        if (source.NominalInputs is { } logicalInputs)
            for (var i = 0; i < parameters.Length; i++)
                if (nominal[i] != null)
                    parameters[i].NullableFlags = NominalInputFlags(logicalInputs[i], surfaceTypes);
        if (source.SurfaceSignature is { } logical)
            for (var i = 0; i < parameters.Length; i++)
                if (projected[i] is { } slot)
                    parameters[i].NullableFlags = SurfaceFlags(logical.Parameters[i], slot, surfaceTypes);
        var result = projectedResult?.Type
            ?? (source.Return is { } resultSlot ? SurfaceVariable(resultSlot) : BirGraphValue.CopyType(targetReturn));
        var draft = Forward(owner, target, refs, referenceBuild, rows, arguments, targetSignature, targetReturn,
            parameters, result, checks, source.Parameters.Select((slot, i) => slot != null || nominal[i] != null || projected[i] != null).ToArray(),
            source.Return != null || projectedResult != null,
            source.Reified.Select(i => KotlinRuntimeTypeWitness.ClrArgument(Variable(i), refs, runtimeKType())), projected, projectedResult);
        if (projectedResult != null)
            draft.Method.RetNullableFlags = SurfaceFlags(source.SurfaceSignature.Return, projectedResult, surfaceTypes);
        return arrayForwarding ? draft with { ArrayFrame = frame } : draft;
    }

    static bool ExternalConstruction(TypeNode type) => WithoutNominalNullability(type) is TypeNode.Fqn {
        Assembly: not null, KotlinAssembly: null, ProducerRelative: not true, LocalDefinition: not true, Args.Length: > 0,
    };

    // A native construction can cross the facade unchanged only if its
    // selected CLR declaration and every binder agree after instantiation.
    static bool ExactExternalConstruction(TypeNode source, TypeNode physical, ReferenceMetadataIndex refs) =>
        ExternalConstruction(source) && WithoutNominalNullability(source) is TypeNode.Fqn named
        && refs.FindSelectedType(named) is { IsVisible: true, IsGenericTypeDefinition: true }
        && MatchesSourceBound(named, WithoutNominalNullability(SignatureValueTypes.Of(physical)), refs);

    sealed record SurfaceSlot(TypeNode Type, CallbackConversionPlan Conversion = null, CallbackAdapter Adapter = null,
        PhysicalDelegateDeclarations.WideBinding Wide = null, TypeNode AnnotationSource = null);

    static OptionalField<int[]> SurfaceFlags(TypeNode source, SurfaceSlot slot, BirTypeLowering.PhysicalTypeContext context) =>
        NullableFlags.ComputeValues(slot.AnnotationSource ?? slot.Adapter?.Annotated(source) ?? source, context.IsValue,
            NullableFlags.Convention.ClrSignature) is { } flags ? OptionalField<int[]>.Of(flags) : default;

    sealed record CallbackShape(TypeNode.Fn Storage, TypeNode.Fn Delegate);

    static CallbackShape CallbackSlots(TypeNode.Fn function, BirTypeLowering.PhysicalTypeContext context)
    {
        if (function.Suspend && function.DelegateParams.Length > BirTypeLowering.CanonicalDelegateMaxArity
            || !function.DelegateParams.Append(function.Ret).All(Scalar)) return null;
        // Include the module's value types and logical text storage. A
        // classifier can also lower to a specialized array requiring its
        // own representation conversion, not just scalar boxing.
        var stored = (TypeNode.Fn)LogicalText.Storage(function);
        var typed = BirTypeLowering.IsWideFunction(stored)
            ? new TypeNode.Fn(false, BirTypeLowering.LowerPhysicalType(BirTypeLowering.DelegateReturnSlot(stored), context, false),
                stored.DelegateParams.Select(p => BirTypeLowering.LowerPhysicalType(p, context, false)).ToArray())
            : (TypeNode.Fn)BirTypeLowering.LowerFnDelegate(stored, context, false);
        if (typed.DelegateParams.Append(typed.Ret).Any(slot => slot is TypeNode.Array
            || FieldLegality.Classify(slot, context.References.IsByRefLikeFqn, out _) != FieldRejection.None)) return null;
        return new(stored, typed);
    }

    // Keep the exact (possibly modified) Kotlin signature on the call.
    // Only the value crossing the public boundary changes delegate shape.
    static SurfaceSlot ProjectCallback(TypeNode source, TypeNode physical,
        BirTypeLowering.PhysicalTypeContext context, bool export)
    {
        if (ClrMemberResolution.FunctionTypeOf(source) is not { Suspend: false } function
            || BirTypeLowering.IsWideFunction(function)
            || CallbackSlots(function, context) is not { Delegate: var typed }) return null;
        var refs = context.References;
        var ordinary = ClrMemberResolution.FunctionTypeOf(SignatureValueTypes.Of(physical));
        if (ordinary == null) return null;
        var erased = (TypeNode.Fn)BirTypeLowering.LowerFnDelegate(ordinary, context, false);
        var surface = BirTypeLowering.SelectedDelegateCarrier(typed, refs);
        var core = BirTypeLowering.SelectedDelegateCarrier(erased, refs);
        return new(surface, export ? new(function, erased, surface, true) : new(function, typed, core, false));
    }

    FacadeDraft ForConcrete(SelectedMethod selected, SourceDeclarationSignature signature,
        BirTypeLowering.PhysicalTypeContext context, Func<TypeNode, TypeNode, TypeNode> project,
        PhysicalDelegateDeclarations declarations, Func<string, string> allocateTypeName, bool genericOwner)
    {
        var target = selected.Method;
        var original = target.Params.OrEmpty();
        // Closed callbacks do not need owner evidence. The core may be CLI
        // virtual solely to implement the owner's existential interface.
        var ordinaryOwner = genericOwner && ClosedCallbackMember(selected.Owner, target, signature);
        if ((genericOwner && !ordinaryOwner) || !Eligible(selected.Owner, target, ordinaryOwner: ordinaryOwner)
            || !target.Ret.HasValue || original.Length != signature.Parameters.Count
            || target.TypeParams.OrEmpty().Length != 0) return null;
        SurfaceSlot Slot(TypeNode source, TypeNode physical, int position)
        {
            if (ordinaryOwner && source is TypeNode.Tv binder)
                return SignatureValueTypes.Of(physical) is TypeNode.Fqn erased
                    && FBoundStarProjectionErasure.IsReferenceRoot(erased, context.References, physicalTypes: true)
                    ? new(binder) : null;
            if (taskCallbacks.TryGetValue((target.DeclarationId.Value, position), out var task))
                return new(task.Slot, Adapter: task);
            if (ClrMemberResolution.FunctionTypeOf(source) is { } function && BirTypeLowering.IsWideFunction(function))
            {
                if (CallbackSlots(function, context) is not { Delegate: var typed }
                    || declarations.WideDelegate(typed, context.References, context.LocalNames) is not { } wide)
                    return null;
                if (position == signature.Parameters.Count)
                    return new(wide.Slot, new(function, typed, wide.Slot, true, wide.Constructor), Wide: wide);
                var file = selected.Owner.File;
                var adapter = ImportWideCallback(file, allocateTypeName(file.FileClass.OrDefault() + "$wideCallback"),
                    function, wide, context.References);
                return new(wide.Slot, Adapter: adapter, Wide: wide);
            }
            // Keep the existing nominal proof symmetric for ordinary inputs
            // and results; a carrier result must still compose with an input.
            return ProjectCallback(source, physical, context, position == signature.Parameters.Count)
                ?? (project(source, physical) is { } nominal ? new SurfaceSlot(nominal) : null);
        }
        var slots = original.Select(FunctionSignatureIdentity.SignatureType).ToArray();
        var projected = signature.Parameters.Select((s, i) => Slot(s, slots[i], i)).ToArray();
        var result = Slot(signature.Return, target.Ret.Value, slots.Length);
        if (result == null && projected.All(slot => slot == null)) return null;
        // Siblings retain their existing storage. For a native application
        // require the same closed CLR declaration as at a generic entry.
        bool Unchanged(TypeNode type, TypeNode physical) => Scalar(type) || type is TypeNode.Array
            or TypeNode.Nullable { Of: TypeNode.Array } or TypeNode.Oblivious { Of: TypeNode.Array }
            || ExactExternalConstruction(type, physical, context.References);
        if (projected.Where((slot, i) => slot == null && !Unchanged(signature.Parameters[i], slots[i])).Any()
            || result == null && !Unchanged(signature.Return, target.Ret.Value)) return null;
        var parameters = original.Select((p, i) => SurfaceParameter(p, projected[i]?.Type ?? slots[i])).ToArray();
        for (int i = 0; i < parameters.Length; ++i)
            if (projected[i] is { Type: not TypeNode.Tv } slot)
                parameters[i].NullableFlags = slot is { Conversion: not null } or { Adapter: not null }
                    ? SurfaceFlags(signature.Parameters[i], slot, context) : NominalInputFlags(signature.Parameters[i], context);
        var draft = Forward(selected.Owner, target, context.References, context.RefBuild, [], [], slots, target.Ret.Value,
            parameters, result?.Type ?? target.Ret.Value, [], projected.Select(slot => slot != null).ToArray(),
            result != null, [], projected, result);
        if (result is { Type: not TypeNode.Tv })
            draft.Method.RetNullableFlags = SurfaceFlags(signature.Return, result, context);
        var views = projected.Append(result).OfType<SurfaceSlot>().ToArray();
        return draft with {
            WideAdapters = views.Where(slot => slot.Wide != null).ToArray(),
            // Only these views prove all changed slots are reference upcasts
            // from the public type to the Kotlin carrier. Callback adapters
            // are conversions and cannot justify an inverse setter.
            NominalView = views.All(slot => slot is { Type: not TypeNode.Tv, Conversion: null, Adapter: null, Wide: null }),
        };
    }

    static BirParameter SurfaceParameter(BirParameter p, TypeNode type) => new() {
        Name = p.Name, Type = BirGraphValue.CopyType(type),
        NullableFlags = p.NullableFlags, Attrs = SurfaceAttributes(p.Attrs),
        Mods = p.Mods.OrDefault()?.Vararg.OrDefault() == true && WithoutNominalNullability(type) is TypeNode.Array
            ? OptionalField<BirModifiers>.Of(new BirModifiers { Vararg = true }) : default,
        Default = p.Default.HasValue
            ? OptionalField<IBirExpression>.Of((IBirExpression)((BirGraphValue)p.Default.Value).DeepClone()) : default,
    };

    const string DisallowNullType = "System.Diagnostics.CodeAnalysis.DisallowNullAttribute";

    static bool HasDisallowNull(BirParameter parameter, TypeNode.Fqn attribute, ReferenceMetadataIndex refs) =>
        parameter.Attrs.OrEmpty().Any(a => a.Attr.OrDefault() is TypeNode.Fqn type
            && refs.SameNominalTypeDefinition(type, attribute));

    static void RequireNonNull(BirParameter parameter, List<IBirStatement> checks, ReferenceMetadataIndex refs, bool referenceBuild)
    {
        if (!referenceBuild) checks.Add(CheckNonNullArgument(parameter, refs));
        var attribute = ClrMemberResolution.CoreOwner(refs, DisallowNullType);
        if (HasDisallowNull(parameter, attribute, refs)) return;
        parameter.Attrs = parameter.Attrs.OrEmpty().Append(new BirAttribute {
            Attr = attribute, AttrAssembly = attribute.Assembly, AttrExternal = true,
            ArgTypes = Array.Empty<TypeNode>(), Args = Array.Empty<IBirAttributeValue>(),
        }).ToArray();
    }

    static BirExpressionStatement CheckNonNullArgument(BirParameter parameter, ReferenceMetadataIndex refs)
    {
        var owner = ClrMemberResolution.CoreOwner(refs, "System.ArgumentNullException");
        var any = ClrMemberResolution.CoreOwner(refs, "System.Object");
        var text = ClrMemberResolution.CoreOwner(refs, "System.String");
        TypeNode[] signature = [any, text];
        var guard = ClrMemberResolution.BindGeneratedStatic(refs, owner, "ThrowIfNull", 0, signature);
        return new BirExpressionStatement { Expr = new BirCallStatic {
            Target = BirStaticTarget.Lowered(owner).Bound(guard), Method = guard.Name, Sig = signature, Ret = guard.ReturnType,
            Args = new IBirExpression[] {
                new BirCast { Type = any, E = new BirLocal { Binding = parameter.Binding }, BoxPhysical = true },
                new BirConstant { Type = text, Value = new BirLiteral.TextLiteral(parameter.Name.Value) },
            },
        } };
    }

    static FacadeDraft Forward(Owner owner, BirFunctionDeclaration target, ReferenceMetadataIndex refs,
        bool referenceBuild, BirTypeParameter[] rows, TypeNode[] arguments, TypeNode[] targetSignature,
        TypeNode targetReturn, BirParameter[] parameters, TypeNode result, List<IBirStatement> checks,
        bool[] castParameters, bool castResult, IEnumerable<IBirExpression> evidence,
        SurfaceSlot[] projected = null, SurfaceSlot projectedReturn = null)
    {
        var facade = new BirFunctionDeclaration {
            Name = target.Name, Vis = target.Vis, Static = owner.Type == null || target.Static.OrDefault(),
            // CompilerGenerated excludes this CLR entry from dll2klib's source
            // API. It does not change the public MethodDef's CLI visibility.
            Generated = true, SourceClrBoundary = true, Params = parameters, Ret = result, TypeParams = rows,
            Attrs = SurfaceAttributes(target.Attrs), RetAttrs = SurfaceAttributes(target.RetAttrs),
            RetNullableFlags = target.RetNullableFlags,
        };
        if (referenceBuild)
        {
            facade.Body = RefBodySquash.LinkedThrowStubBody(refs);
            return new(facade, null);
        }

        var values = parameters.Select((p, i) => {
            var local = new BirLocal { Binding = p.Binding };
            if (projected?[i]?.Adapter is { } adapter) return ConvertCallback(local, adapter);
            return castParameters[i] ? new BirCast { Type = SignatureValueTypes.Of(targetSignature[i]), E = local,
                BoxPhysical = true, CallbackConversion = projected?[i]?.Conversion } : (IBirExpression)local;
        }).Concat(evidence).ToArray();
        var selectedOwner = owner.Self();
        var selection = RuntimeMethodDefinitions.IdentityOf(target);
        IBirExpression call = facade.Static.Value
            ? new BirCallStatic { Target = BirStaticTarget.Lowered(selectedOwner), LocalMethodDefinition = selection,
                Method = target.Name, TypeArgs = arguments, Args = values, Sig = targetSignature, Ret = targetReturn }
            : new BirCallInstance { Target = BirInstanceTarget.Lowered(selectedOwner), LocalMethodDefinition = selection,
                Method = target.Name, TypeArgs = arguments, Args = values, Sig = targetSignature, Ret = targetReturn,
                Recv = new BirThis(), Virtual = false };
        IBirStatement[] body = SignatureValueTypes.IsVoid(targetReturn)
            ? [new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of(call) }]
            : [new BirReturn { Value = OptionalField<IBirExpression>.Of(projectedReturn?.Adapter is { } callback
                ? ConvertCallback(call, callback) : castResult
                ? new BirCast { Type = result, E = OptionalField<IBirExpression>.Of(call), BoxPhysical = true,
                    CallbackConversion = projectedReturn?.Conversion }
                : call) }];
        facade.Body = checks.Count == 0 ? body : checks.Concat(body).ToArray();
        return new(facade, call);
    }

    static BirIf CheckBound(TypeNode argument, string predicate, string name, ReferenceMetadataIndex refs)
    {
        var split = predicate.LastIndexOf('.');
        var boolean = ClrMemberResolution.CoreOwner(refs, "System.Boolean");
        var text = ClrMemberResolution.CoreOwner(refs, "System.String");
        var test = LocalRuntimeStaticCalls.Call(predicate[..split], predicate[(split + 1)..], boolean,
            [ClrMemberResolution.CoreOwner(refs, "System.Type")], null, new BirClassReference { Type = argument });
        var message = new BirConstant { Type = text,
            Value = new BirLiteral.TextLiteral($"The generic type argument must satisfy {name}.") };
        return new BirIf { Branches = new[] { new BirBranch {
            Cond = new BirBinaryOperation { Op = "==", Lhs = test, Rhs = new BirConstant {
                Type = boolean, Value = new BirLiteral.BooleanLiteral(false) } },
            Body = new IBirStatement[] { new BirThrow { Value = ClrMemberResolution.CoreConstruction(refs,
                "System.ArgumentException", [text], [message]) } }
        } } };
    }

    // The preserved source bound is not an input to physical lowering. In
    // particular, a source application can omit arguments required by the
    // selected CLR owner's representation frame. Require an exact witness in
    // a rebased physical constraint; don't reconstruct an absent one.
    static bool MatchesSourceBound(TypeNode source, TypeNode physical, ReferenceMetadataIndex refs)
    {
        if (source is TypeNode.Tv { Scope: "method", DefinitelyNotNull: not true } sourceVariable)
            return physical is TypeNode.Tv { Scope: "method" } variable && variable.I == sourceVariable.I;
        if (source is not TypeNode.Fqn sourceType || physical is not TypeNode.Fqn physicalType
            || !refs.SameNominalTypeDefinition(sourceType, physicalType)) return false;
        var sourceArguments = sourceType.Args ?? [];
        var physicalArguments = physicalType.Args ?? [];
        return sourceArguments.Length == physicalArguments.Length && sourceArguments.Zip(physicalArguments,
            (left, right) => MatchesSourceBound(left, right, refs)).All(matches => matches);
    }
}
