using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using Def = SupertypeGraph.Def;

static partial class KotlinOverrideSlotBridge
{
    // A fresh current physical view, not the original source-eligibility inventory.
    sealed class FinalSourceContext
    {
        internal readonly SourceSelectionIndex Index;
        internal readonly OverrideViews Views;
        internal readonly ReferenceMetadataIndex References;
        internal readonly ValueTypeOracle IsValue;
        internal readonly GenericRepresentationPolicy Representations;
        internal readonly IReadOnlySet<string> LocalNames;
        internal readonly bool ReferenceBuild;
        internal readonly BirTypeLowering.PhysicalTypeContext MetadataProjection;
        internal readonly BirTypeLowering.PhysicalTypeContext SlotProjection;
        internal readonly IReadOnlySet<CovariantInterfaceReturnBridge.SourceBridgedSlot> Covariant;
        internal readonly Func<TypeNode, bool> HasClassifier;
        internal readonly IReadOnlyDictionary<string, Def> AuthoredHierarchy;
        internal readonly SupertypeGraph.NullableEdgeProjections NullableEdges;
        readonly IReadOnlyDictionary<string, Def> originalHierarchy;
        readonly SupertypeGraph.NullableEdgeProjections localViewEdges;
        internal InnerApplicationOrder SourceApplicationOrder => localViewEdges?.SourceOrder;
        internal Action<BirFileDeclaration> NeedNativeCursor;
        internal Action CursorDemand(IBirTypeDeclaration owner) => NeedNativeCursor == null ? null : () => NeedNativeCursor(files[owner]);
        readonly IReadOnlyDictionary<string, string> carriers;
        readonly IReadOnlyDictionary<string, NullableRepresentationFrame> applications;
        readonly Dictionary<IBirTypeDeclaration, BirFileDeclaration> files = new(ReferenceEqualityComparer.Instance);
        readonly Action<BirFileDeclaration, IBirTypeDeclaration, BirFunctionDeclaration, BirGraphValue> materialized;
        internal readonly Dictionary<BirFunctionDeclaration, string> ExactSources = new(ReferenceEqualityComparer.Instance);
        internal readonly Dictionary<string, ReverseEnumeratorBridgeSynthesis.SlotReservation> IterationSlots = new(StringComparer.Ordinal);
        internal readonly Dictionary<IBirTypeDeclaration, List<SourceInsertBinding>> SourceInserts = new(ReferenceEqualityComparer.Instance);
        internal IReadOnlyDictionary<string, string> PreferredNames;

        internal string PreferredName(string id, string name) =>
            id == null ? name : PreferredNames.GetValueOrDefault(id, name);

        internal string PreferredName(BirFunctionDeclaration method) =>
            PreferredName(method.DeclarationId.OrDefault(), method.Name.OrDefault());

        internal FinalSourceContext(IReadOnlyList<BirFileDeclaration> roots, ValueTypeOracle isValue,
            ReferenceMetadataIndex references, IReadOnlySet<string> localNames, bool referenceBuild,
            GenericRepresentationPolicy representations, IReadOnlySet<CovariantInterfaceReturnBridge.SourceBridgedSlot> covariant,
            IReadOnlyDictionary<string, string> carriers, Func<TypeNode, bool> hasClassifier,
            Action<BirFileDeclaration, IBirTypeDeclaration, BirFunctionDeclaration, BirGraphValue> materialized,
            IReadOnlyDictionary<string, Def> authoredHierarchy, SupertypeGraph.NullableEdgeProjections nullableEdges,
            AliasDeclarationTransitions aliases, IReadOnlyDictionary<string, Def> originalHierarchy = null,
            SupertypeGraph.NullableEdgeProjections localViewEdges = null)
        {
            Index = CreateSourceSelection(roots); Views = new(Index.Declarations, aliases);
            References = references; IsValue = isValue; LocalNames = localNames; ReferenceBuild = referenceBuild;
            SlotProjection = new(references, refBuild: referenceBuild, isValue: isValue, localTypes: localNames);
            if (referenceBuild) MetadataProjection = SlotProjection;
            Representations = representations; Covariant = covariant; this.carriers = carriers;
            HasClassifier = hasClassifier ?? throw new ArgumentNullException(nameof(hasClassifier));
            AuthoredHierarchy = authoredHierarchy;
            NullableEdges = nullableEdges;
            this.originalHierarchy = originalHierarchy;
            this.localViewEdges = localViewEdges;
            this.materialized = materialized;
            foreach (var file in roots)
                foreach (var declaration in file.Types.OrEmpty()) files[declaration] = file;
            var frames = new SpellingOverlay<NullableRepresentationFrame>(references.Vocabulary.NullableFrames);
            foreach (var definition in Index.Definitions.Values)
                if (Views.Owner(definition).Frame is { } frame) frames[definition.Name] = frame;
            applications = new InnerApplicationFrames(roots, references).Project(frames, retainPhysicalOrder: true);
            foreach (var definition in Index.Definitions.Values.Where(value => value.Kind == "interface"))
                foreach (var method in Index.Declarations[definition.Name].Methods.OrEmpty())
                    if (method.ClrInterfaceSlotBridge.OrDefault()
                        && method.KotlinPropertyAccessorCarrier.OrDefault()?.SourceAssociation.OrDefault() is string association)
                        ExactSources[method] = association;
        }

        internal NullableRepresentationTypes Mapping(Def definition, NullableRepresentationFrame method = null) => new(Views.Owner(definition).Frame,
            method, applications, policy: Representations);
        internal TypeNode Physical(TypeNode type) => BirTypeLowering.LowerPhysicalType(type, SlotProjection, typeArg: false);
        internal TypeNode InterfaceApplicationKey(TypeNode type) => ClrMemberResolution.SelectedPhysicalSlotKey(Physical(type), References);
        internal Func<TypeNode, TypeNode, bool> SelectedInterfaceProjection(Def definition) =>
            SupertypeGraph.SelectedNullableInterfaceProjection(definition.Name, AuthoredHierarchy, References, NullableEdges, InterfaceApplicationKey);
        // Override edges retain the original application. Match it through every recorded
        // projection, using the linked TypeDef keys for referenced ancestors.
        internal Func<TypeNode, TypeNode, bool> SelectedReferencedViewProjection(Def definition) =>
            SupertypeGraph.SelectedNullableInterfaceProjection(definition.Name, originalHierarchy, References, localViewEdges,
                InterfaceApplicationKey, Index.Definitions, sourceKey: AuthoredApplicationKey);
        // Identify a referenced classifier by its selected TypeDef, retaining the
        // authored arguments. They do not include physical companion slots.
        TypeNode AuthoredApplicationKey(TypeNode type) =>
            SourceDeclarationSignature.RewriteType(type, named => named with {
                Name = named.KotlinAssembly == null ? named.Name : References.SelectedKotlinType(named).MetadataName,
                KotlinAssembly = named.KotlinAssembly is { } scope ? References.LinkAssemblyName(scope) : null,
                Classifier = null,
            });
        internal Func<TypeNode, TypeNode, bool> SelectedLocalViewProjection(Def definition) =>
            SupertypeGraph.SelectedNullableInterfaceProjection(definition.Name, originalHierarchy, References, localViewEdges,
                OverrideLineageType, Index.Definitions, includeBaseClasses: true);
        internal Func<TypeNode, TypeNode, bool> SelectedInheritedInterfaceApplication(Def definition)
        {
            var mapping = Mapping(definition);
            var projected = SelectedInterfaceProjection(definition);
            // Inherited facts keep their source frame. Map it into the current
            // owner's slots before testing the reached interface application.
            return (source, physical) => InterfaceApplicationKey(mapping.Slot(source)) == InterfaceApplicationKey(physical)
                || projected?.Invoke(source, physical) == true;
        }
        internal TypeNode[] Annotation(TypeNode.Fqn type) => BirTypeLowering.AnnotationArguments(type,
            new BirTypeLowering.PhysicalTypeContext(References,
            refBuild: ReferenceBuild,
            isValue: IsValue,
            localTypes: LocalNames ?? Index.Definitions.Keys.ToHashSet(StringComparer.Ordinal)));
        internal bool Assignable(TypeNode source, TypeNode target, bool boxing = false) =>
            FBoundStarProjectionErasure.IsClrAssignable(source, target, Index.Declarations, References,
                physicalTypes: true, allowBoxing: boxing);
        internal TypeNode.Fqn CarrierConstruction(TypeNode exact, TypeNode view)
        {
            static TypeNode Core(TypeNode type) => type switch {
                TypeNode.Nullable nullable => Core(nullable.Of), TypeNode.Oblivious oblivious => Core(oblivious.Of), _ => type,
            };
            return Core(exact) is TypeNode.Fqn { Args.Length: > 0 } construction
                && Core(view) is TypeNode.Fqn carrier
                && (construction.DeclarationAssembly == null && carrier.DeclarationAssembly == null
                    && carriers?.TryGetValue(construction.Name, out var local) == true && local == carrier.Name
                    || References.IsReferenceExistentialCarrierOf(construction, carrier))
                ? construction : null;
        }
        internal bool CarrierSeam(TypeNode left, TypeNode right) =>
            CarrierConstruction(left, right) != null || CarrierConstruction(right, left) != null;
        internal string CarrierOf(Def owner) => carriers?.GetValueOrDefault(owner.Name);
        internal void Append(IBirTypeDeclaration owner, BirFunctionDeclaration method)
        {
            owner.Methods = owner.Methods.OrEmpty().Append(method).ToArray();
            materialized?.Invoke(files[owner], owner, method, null);
        }
        internal BirMethodImpl Attach(IBirTypeDeclaration owner, BirFunctionDeclaration method, BirMethodImpl descriptor, bool isInterface)
        {
            var previous = isInterface ? method.ClrInterfaceImpls : method.ClrBaseImpls;
            var attached = AddSourceImpl(method, descriptor, isInterface);
            if (!previous.OrEmpty().Any(value => ReferenceEquals(value, attached)))
                materialized?.Invoke(files[owner], owner, null, attached);
            return attached;
        }
    }

    internal static IReadOnlyDictionary<string, ReverseEnumeratorBridgeSynthesis.SlotReservation> ApplyAll(IReadOnlyList<BirFileDeclaration> roots, ValueTypeOracle isValue,
        ReferenceMetadataIndex refs, IReadOnlySet<string> localTypeNames, bool refBuild,
        GenericRepresentationPolicy representations,
        IReadOnlySet<CovariantInterfaceReturnBridge.SourceBridgedSlot> covariantBridgedSlots,
        IReadOnlyDictionary<string, string> localCarriers, Func<TypeNode, bool> hasClassifier,
        Action<BirFileDeclaration, IBirTypeDeclaration, BirFunctionDeclaration, BirGraphValue> onMaterialized = null,
        Action<BirFileDeclaration> needNativeCursor = null, Action<Action> completeSourceInsert = null,
        IReadOnlyDictionary<string, Def> authoredHierarchy = null, SupertypeGraph.NullableEdgeProjections nullableEdges = null,
        AliasDeclarationTransitions aliases = null, IReadOnlyDictionary<string, Def> originalHierarchy = null,
        SupertypeGraph.NullableEdgeProjections localViewEdges = null)
    {
        var context = new FinalSourceContext(roots, isValue, refs, localTypeNames, refBuild,
            representations, covariantBridgedSlots, localCarriers, hasClassifier, onMaterialized, authoredHierarchy,
            nullableEdges, aliases, originalHierarchy, localViewEdges) { NeedNativeCursor = needNativeCursor };
        foreach (var definition in context.Index.Definitions.Values.Where(value => value.Kind is "class" or "interface").ToArray())
            ApplyFinalSourceOwner(definition, context);
        // Allocation on every interface must finish before any class consumes an exact DIM relation.
        // Consult the same selected slot-name rule as final allocation, before any
        // name-dependent collision repair. No MethodDef or overload is allocated here.
        context.PreferredNames = new DeclarationIdentityBinding.PhysicalNamePlan(roots, refs).PreferredNames;
        foreach (var definition in context.Index.Definitions.Values.Where(value => value.Kind == "class").ToArray())
            RepairFinalSourceDefaults(definition, context);
        if (completeSourceInsert != null) completeSourceInsert(PublishSourceInserts(context));
        foreach (var declaration in context.Index.Declarations.Values)
            foreach (var method in declaration.Methods.OrEmpty()) method.SuspendTaskOnlyBridge = default;
        return context.IterationSlots;
    }

    static void ApplyFinalSourceOwner(Def definition, FinalSourceContext context)
    {
        var declaration = context.Index.Declarations[definition.Name];
        if (!declaration.Methods.HasValue) return;
        var owner = context.Views.Owner(definition);
        var ownArguments = ClassOwnArgs(definition);
        var mapping = context.Mapping(definition);
        var refs = context.References; var isValue = context.IsValue; var defs = context.Index.Definitions;
        var selectedInterfaceApplication = context.SelectedReferencedViewProjection(definition);
        var inheritedInterfaceApplication = context.SelectedInheritedInterfaceApplication(definition);
        var inherited = new Dictionary<OverrideMethod, SelectedInheritedSourceMethod>();
        foreach (var selected in SelectInheritedMethods(owner, defs, context.Views, refs,
                     SourceInheritedFacts(declaration, false), false, false, false, inheritedInterfaceApplication))
            inherited.Add(context.Views.Method(selected.Method), selected);
        if (definition.Kind == "class")
            foreach (var selected in SelectInheritedMethods(owner, defs, context.Views, refs,
                         SourceInheritedFacts(declaration, true).Where(fact =>
                             fact.ImplementationOwner is TypeNode.Fqn body && fact.Header.Overrides.OrEmpty().Any(edge =>
                                 edge.Owner.OrDefault() is TypeNode.Fqn target
                                 && !SupertypeGraph.ReachesDeclaration(body, target, defs, refs)
                                 && !SupertypeGraph.ReachesDeclaration(target, body, defs, refs))),
                         false, true, false, inheritedInterfaceApplication))
                inherited.Add(context.Views.Method(selected.Method), selected);
        var candidates = owner.Methods.Concat(inherited.Keys).ToArray();
        var signatures = inherited.ToDictionary(pair => pair.Key, pair => pair.Value.SelectionParameters);
        var bridges = new Dictionary<(ForwarderKey Target, bool RejectNullQuery), BirFunctionDeclaration>();
        var covariantForwarders = declaration.Methods.OrEmpty()
            .Where(method => method.OverrideAdapterGroup is OverrideAdapterOrigin { DirectCovariantTarget: not null })
            .ToLookup(method => ((OverrideAdapterOrigin)method.OverrideAdapterGroup).DirectCovariantTarget);
        var claims = new Dictionary<(OverrideMethod Body, string Shape), List<SelectedSlot>>();
        var carrier = context.CarrierOf(definition);
        Def declaredFaces = null;
        Def Authored() => declaredFaces ??= DeclaredFaces(definition, carrier);
        HashSet<TypeNode> baseFaces = null, authoredFaces = null;
        TypeNode FaceKey(TypeNode type) => ClrMemberResolution.MethodImplComparisonType(context.Physical(type), refs);
        HashSet<TypeNode> Interfaces(Def roots) => SupertypeGraph.Reachable(roots, defs, refs)
            .Where(edge => edge.isInterface).Select(edge => FaceKey(edge.spec)).ToHashSet();
        bool BaseHas(TypeNode.Fqn face) => definition.Base != null
            && (baseFaces ??= Interfaces(new Def { Base = definition.Base })).Contains(FaceKey(face));
        bool ReintroducesBaseFace(TypeNode.Fqn face) => BaseHas(face)
            && (authoredFaces ??= Interfaces(Authored())).Contains(FaceKey(face));
        Dictionary<BirFunctionDeclaration, HashSet<BirOverride>> finalClassOverrides = null;
        HashSet<BirFunctionDeclaration> bridgedClassOverrides = null;
        foreach (var method in declaration.Methods.OrEmpty())
        {
            if (!method.Override.OrDefault() || method.FakeOverride.OrDefault()) continue;
            var borrowed = method.Overrides.OrEmpty().Where(edge => edge.FinalClassImplementation.OrDefault()).ToArray();
            if (borrowed.Length == 0) continue;
            foreach (var edge in borrowed)
                if (!edge.NativeMethodKey.HasValue || edge.Owner.OrDefault() is not TypeNode.Fqn face
                    || refs.DefinitionOf(face) is not { IsInterface: true })
                    throw new InvalidOperationException("A final class implementation view has no selected CLR interface slot");
            (finalClassOverrides ??= new(ReferenceEqualityComparer.Instance))
                .Add(method, new HashSet<BirOverride>(borrowed, ReferenceEqualityComparer.Instance));
        }
        var ordinal = 0;
        var enumeration = context.ReferenceBuild ? null : ReverseEnumeratorBridgeSynthesis.ReserveSlots(
            definition, defs, refs, context.Index.Declarations, context.IterationSlots);
        bool CanPassAsObject(TypeNode type, OverrideMethod method)
        {
            type = SignatureValueTypes.Of(context.Physical(type));
            if (type is TypeNode.Nullable nullable) return CanPassAsObject(nullable.Of, method);
            if (type is TypeNode.Oblivious oblivious) return CanPassAsObject(oblivious.Of, method);
            if (type is TypeNode.Fqn named) return !refs.IsByRefLikeFqn(named);
            if (type is TypeNode.Tv variable)
            {
                var parameters = variable.Scope == "type" ? TypeParameterFrame.Declarations(declaration).ToArray() : method.TypeParameters ?? [];
                return variable.I >= 0 && variable.I < parameters.Length
                    && !parameters[variable.I].SpecialConstraints.OrEmpty().Contains("allowsRefStruct");
            }
            return type is TypeNode.Array or TypeNode.Fn;
        }
        bool CanReturn(TypeNode source, TypeNode target, OverrideMethod method)
        {
            // A narrowed value result needs a lift, not CLR reference covariance. The
            // selected MethodDef can spell Nullable<V> as a scoped CLR construction.
            if (ClrDeclarationMatching.StructuralNullable(target, refs) is TypeNode.Nullable nullable
                && ClrMemberResolution.MethodImplComparisonType(source, refs)
                    == ClrMemberResolution.MethodImplComparisonType(nullable.Of, refs)) return true;
            var semantic = method.Source?.RetKotlinType.OrDefault() ?? method.Header?.RetKotlinType.OrDefault();
            // Prove the declared construction's conversion, not the erased carrier's.
            // Keep the ordinary checked cast at the actual CLR return boundary.
            if (context.CarrierConstruction(semantic, source) is { } classifier
                && NullableGenericErasure.EraseArgument(context.Mapping(definition, method.Frame).Slot(classifier), isValue) is TypeNode.Fqn construction
                && SupertypeGraph.ReachableFromClass(construction, defs, refs)
                    .Any(edge => context.Assignable(context.Physical(edge.spec), target))) return true;
            if (LowersToObject(source, refs) && semantic is TypeNode.Tv variable)
                source = (variable.Scope == "method" ? method.Frame : mapping.OwnerFrame)?.Variable(variable,
                    NullableRepresentationFrame.Role.Ordinary) ?? variable;
            var seen = new HashSet<TypeNode.Tv>();
            bool Prove(TypeNode value)
            {
                if (!CanPassAsObject(value, method)) return false;
                if (context.Assignable(value, target, boxing: true)) return true;
                if (value is not TypeNode.Tv tv || !seen.Add(tv)) return false;
                var parameters = tv.Scope == "type" ? TypeParameterFrame.Declarations(declaration).ToArray() : method.TypeParameters ?? [];
                return tv.I >= 0 && tv.I < parameters.Length
                    && parameters[tv.I].Constraints.OrEmpty().Any(bound => Prove(context.Physical(bound)));
            }
            return Prove(source);
        }
        var localViewProjection = context.SelectedLocalViewProjection(definition);
        SelectSlots(owner, defs, context.Views, candidates, ownArguments, isValue, refs,
            Phase.PhysicalBridges, context.ReferenceBuild, context.LocalNames, mapping, context.Representations,
            context.CarrierSeam, Fill, signatures, metadataProjection: context.MetadataProjection,
            physicalSlotType: context.Physical, inheritedOwner: method => inherited[method].Owner,
            selectedInterfaceApplication: selectedInterfaceApplication,
            selectedLocalViewApplication: localViewProjection,
            sourceApplicationOrder: context.SourceApplicationOrder);
        if (bridgedClassOverrides != null)
            foreach (var method in bridgedClassOverrides)
            {
                // A separate MethodDef now owns the selected class slot. An implicit
                // override on the adapted body can collide with that same slot after
                // canonical generic sharing, even when their open signatures differ.
                // Wait for all selections: the body may still own another class slot.
                if (!method.RequiresClrOverride.OrDefault() && !method.PendingOverrideOwner.HasValue
                    && method.ClrBaseImpls.OrEmpty().Length == 0
                    && method.LocalMethodDefinition?.ImplicitDispatchSlots?.Any(edge => !edge.IsInterface) != true)
                    method.Override = false;
            }
        if (finalClassOverrides != null)
            foreach (var (method, unresolved) in finalClassOverrides)
            {
                if (unresolved.FirstOrDefault() is { } edge)
                {
                    var face = (TypeNode.Fqn)edge.Owner.Value;
                    var position = method.Pos.OrDefault();
                    throw new BirLoweringException("DOTKTFINAL001", position?.F.OrDefault(), position?.L.OrDefault() ?? 0,
                        position?.C.OrDefault() ?? 0,
                        $"'{definition.Name}.{method.Name.OrDefault()}' cannot override a final CLR class implementation; "
                        + $"explicitly reintroduce '{face.Name}' to implement its interface slot");
                }
                // The selected interface slot is reintroduced. The Kotlin
                // declaration gets a new virtual, never a final class override.
                method.Override = false;
                method.Virtual = true;
                if (method.Mods.OrDefault() is { } mods && mods.Override.OrDefault()
                    && !mods.Open.OrDefault() && !method.Abstract.OrDefault())
                    method.ClrFinal = true;
            }

        // A fake override may name a descendant as the slot owner although its selected MethodDef
        // belongs to the constructed provider. That path is not another abstract sibling obligation.
        bool IsInheritedDefaultAlias(SelectedInheritedSourceMethod selected, TypeNode.Fqn provider, SelectedSlot slot) =>
            SourceDeclarationId(selected.DeclarationId) is { } id
            && SourceDeclarationId(slot.SelectedReferencedDeclarationId ?? slot.SelectedLocal?.DeclarationId) == id
            && ReachesFromDeclaredPhysicalInterface(new Def { Interfaces = [slot.DescriptorSpec] }, provider,
                defs, refs, isValue, context.LocalNames);

        void Fill(SelectedSlot slot)
        {
            var implementation = slot.Implementation;
            System.Reflection.MethodInfo SelectedPhysicalInterfaceSlot() => slot.NativeInterfaceMethod
                ?? refs.SelectedReferenceMethod(slot.SelectedReferenceOverride?.PhysicalDeclarationId
                    ?? slot.SelectedReferencedDeclarationId);
            if (slot.IsInterface && enumeration?.Owns(slot.DescriptorSpec, slot.DescriptorMember,
                    implementation.Arity, slot.Parameters, slot.Return, context.Physical, refs) == true) return;
            inherited.TryGetValue(implementation, out var selectedBody);
            if (selectedBody != null && !slot.IsInterface) return;
            // A DIM supplies its own interface chain, but cannot supply a distinct
            // abstract slot declared on a sibling that the class also implements.
            if (selectedBody?.DefaultProvider is { } provider && (slot.HasDefault
                || IsInheritedDefaultAlias(selectedBody, provider, slot)
                || SupertypeGraph.Reaches(provider, slot.SemanticSpec, defs, refs)
                || slot.Referenced && ReachesFromDeclaredPhysicalInterface(new Def { Interfaces = [provider] },
                    slot.DescriptorSpec, defs, refs, isValue, context.LocalNames))) return;
            // A generated carrier exposes inherited interfaces, including properties whose
            // Kotlin owner spelling differs from the selected constructed CLR declaring type.
            var faces = slot.IsInterface && slot.Referenced && carrier != null
                && slot.DescriptorSpec.Name != carrier && BaseHas(slot.DescriptorSpec) ? Authored() : definition;
            // ICollection<T>.Remove accepts a query, including null for CLR reference T.
            // A Kotlin non-null implementation has a stricter domain. Check at the
            // interface entry, without bypassing a derived reimplementation of Remove.
            bool NonNullQueryDomain()
            {
                var parameter = implementation.Parameters[0];
                if (parameter.NullableAnnotations is [2, ..]) return false;
                var declared = selectedBody?.SelectionParameters[0] ?? parameter.KotlinType ?? parameter.Type;
                if (declared is TypeNode.Tv variable)
                    declared = ErasedElementValues.ErasedBound(variable, null, OwnerBounds(owner),
                        type => type is TypeNode.Fqn named && (named.DeclarationAssembly == null && defs.TryGetValue(named.Name, out var local)
                            ? local.Kind == "interface" : refs?.IsInterfaceType(named) == true), refs?.Vocabulary.NullableFrames);
                return declared is TypeNode.Fqn classifier ? classifier.Name != "object" && !isValue(classifier) : declared is TypeNode.Array or TypeNode.Fn;
            }
            var rejectNullQuery = slot.IsInterface && slot.Parameters.Length == 1
                && (slot.Referenced
                    ? slot.SelectedReferenceOverride is { Owner: TypeNode.Fqn { Name: "kotlin.collections.MutableCollection" },
                        Member: "remove", Kind: "method", DeclarationId: not null }
                    : slot.SemanticSpec.Name == "kotlin.collections.MutableCollection" && slot.IdentityName == "remove")
                && NonNullQueryDomain();
            var reimplements = slot.IsInterface && definition.Kind == "class"
                && (rejectNullQuery && selectedBody == null || ReachesFromDeclaredInterface(faces, slot.SemanticSpec, defs, refs)
                    || slot.Referenced && ReachesFromDeclaredPhysicalInterface(faces, slot.DescriptorSpec,
                        defs, refs, isValue, context.LocalNames));
            var reintroducesBaseFace = slot.Referenced && reimplements && ReintroducesBaseFace(slot.DescriptorSpec);
            // Use the exact selected edge and the descriptor in its physical
            // frame. The source application can contain nullable owner arguments
            // whose slots differ from those in the emitted base and interface edges.
            if (reintroducesBaseFace && slot.NativeInterfaceMethod != null
                && slot.SelectedReferenceOverride?.Row is { } selectedEdge
                && implementation.Source is { } overrideBody
                && finalClassOverrides?.TryGetValue(overrideBody, out var unresolved) == true)
                unresolved.Remove(selectedEdge);
            var inheritedDefault = slot.IsInterface && definition.Kind == "class" && !reimplements
                && slot.HasDefault && (selectedBody?.IsDefault != false || slot.Referenced
                    && refs.IntroducesBodyOutsideInterfaceMap(selectedBody.Owner, selectedBody.MethodDefinition, slot.DescriptorSpec));
            if (inheritedDefault && slot.Referenced && HasNativeBaseMapping(definition, defs, refs,
                    context.Physical, slot.DescriptorSpec, SelectedPhysicalInterfaceSlot()))
                inheritedDefault = false;
            if (slot.IsInterface && definition.Kind == "class" && !reimplements && !inheritedDefault) return;
            bool HasSlotName(OverrideMethod method)
            {
                if ((method.ExplicitClrName ?? method.Name) == slot.DescriptorMember) return true;
                return method.Property(out var property, out var accessor) && property != null && accessor != null
                    && KotlinPropertyAccessors.PhysicalName(property, accessor) == slot.DescriptorMember;
            }
            if (slot.IsInterface && reimplements && slot.Referenced && !BaseHas(slot.DescriptorSpec)
                && slot.NativeInterfaceMethod is { } declaredSlot
                && selectedBody is { IsDefault: false, MethodDefinition: not null } && definition.Base is { } firstBase
                && context.Physical(selectedBody.Owner) is TypeNode.Fqn selectedDeclaring
                && context.Physical(slot.DescriptorSpec) is TypeNode.Fqn application)
            {
                TypeNode ParameterKey(TypeNode type) => ClrMemberResolution.MethodImplComparisonType(
                    SignatureValueTypes.Of(BirTypeLowering.CanonicalPhysicalSlotType(context.Physical(type))), refs);
                var slotParameters = slot.Parameters.Select(ParameterKey).ToArray();
                var slotKey = slot.SelectedReferenceOverride?.Row?.NativeMethodKey.OrDefault();
                bool OwnsCandidate(OverrideOwner candidate, TypeNode[] arguments) => candidate.Methods.Any(method => {
                    if (method.Static || method.Arity != implementation.Arity) return false;
                    if (slotKey != null && method.Overrides.Any(edge => edge.Row?.NativeMethodKey.OrDefault() == slotKey))
                        return true;
                    if (!HasSlotName(method)) return false;
                    var parameters = method.Parameters;
                    return parameters.Length == slotParameters.Length && parameters.Zip(slotParameters).All(pair =>
                        pair.First.Type == null || Equals(ParameterKey(SupertypeGraph.SubstOwnerTvs(pair.First.Type, arguments)), pair.Second));
                });
                if (!OwnsCandidate(owner, ownArguments))
                foreach (var (baseSpec, _) in SupertypeGraph.ReachableFromClass(firstBase, defs, refs).Where(edge => !edge.isInterface))
                {
                    if (baseSpec.DeclarationAssembly == null && defs.TryGetValue(baseSpec.Name, out var localBase))
                    {
                        if (OwnsCandidate(context.Views.Owner(localBase), baseSpec.Args ?? [])) break;
                        continue;
                    }
                    // An exact inherited native body needs no forwarding call
                    // and no conversion through Kotlin's representation.
                    if (context.Physical(baseSpec) is TypeNode.Fqn native
                        && refs.UsesInheritedNativeBodyForNewInterface(native, selectedDeclaring, selectedBody.MethodDefinition,
                            application, declaredSlot)) return;
                    break;
                }
            }
            var typeParameters = SubstituteParameters(slot.TypeParameters, slot.SemanticSpec.Args ?? []);
            var nativeMethodFrame = slot.NativeMethod != null
                && slot.SelectedReferenceOverride?.Row?.NativeMethodKey.HasValue == true
                && typeParameters is { Length: > 0 } ? typeParameters : null;
            var nativeMetadata = slot.IsInterface && slot.Referenced
                && IsNativeSlotOwner(slot.SemanticSpec, defs, refs) ? context.MetadataProjection : null;
            (OverrideMethod Body, string Shape)? classClaim = null;
            List<SelectedSlot> classDeclarations = null;
            if (!slot.IsInterface)
            {
                string Key(TypeNode type) => SupertypeGraph.TypeKey(BirTypeLowering.CanonicalPhysicalSlotType(context.Physical(type)));
                // This groups candidates for the selected override-lineage proof, not
                // MethodImpl signatures. A local override can still be waiting for
                // the modifiers already present on its imported base declaration.
                var shape = slot.DescriptorMember + "`" + implementation.Arity + "("
                    + string.Join(",",slot.Parameters.Select(Key)) + ")->" + Key(slot.Return)
                    + MethodTypeParameterShapeKey(typeParameters,ownArguments,
                        type => BirTypeLowering.CanonicalPhysicalSlotType(context.Physical(type)))
                    + (slot.UnitValueReturn ? "[value-return]" : "");
                classClaim = (implementation, shape);
                if (claims.TryGetValue(classClaim.Value, out classDeclarations)
                    && classDeclarations.Any(previous => ShadowsBaseSlot(previous, slot, defs, refs, context.SourceApplicationOrder, localViewProjection)))
                {
                    DeclarationSignatureIdentity.RecordShadowedClassSlot(implementation.Source,
                        SourceDeclarationId(slot.SelectedReferencedDeclarationId ?? slot.SelectedLocal?.DeclarationId),
                        context.Physical(slot.DescriptorSpec), slot.ReferenceMethod);
                    return;
                }
            }
            var descriptorReturn = slot.SignatureReturn ?? slot.Return;
            var fit = AssessFit(implementation, ownArguments, slot.Parameters, slot.Return, slot.UnitValueReturn,
                slot.Signature, slot.IsInterface, slot.Referenced, slot.DescriptorSpec, slot.PropertyAccessor,
                Phase.PhysicalBridges, selectedBody != null, isValue, refs, context.LocalNames, mapping,
                context.Physical, context.CarrierSeam, (source,target) => context.Assignable(source,target),
                type => CanPassAsObject(type, implementation), (source,target) => CanReturn(source,target,implementation),
                () => HasExistingFinalSourceBridge(declaration, slot, Descriptor(slot.SelectedLocal?.DeclarationId), typeParameters, context),
                () => implementation.Source != null && context.Covariant?.Contains(new(
                    implementation.Source, CovariantInterfaceReturnBridge.DescriptorKey(slot.DescriptorSpec,
                        slot.DescriptorMember, implementation.Arity, slot.Parameters, slot.Return, refs, isValue))) == true,
                context.HasClassifier, nativeMetadata, slot.NativeBaseParameterViews,
                slot.DeclaredParameters, slot.DeclaredReturn);
            if (fit == null) return;
            if (classClaim is { } claim && slot.SelectedLocal != null)
            {
                if (classDeclarations == null) claims[claim] = classDeclarations = new();
                classDeclarations.Add(slot);
            }
            ApplyDeclarationEdits(implementation, ownArguments, slot.Parameters, slot.Return, fit,
                Phase.PhysicalBridges, isValue, context.Annotation, slot.DeclaredReturn);
            // A same-value fit does not prove that a body implements the selected
            // CLI signature. In particular, an inherited source forwarder can
            // have no discriminator of its own. Keep it as the callee and relay
            // through an entry carrying the selected signature when needed.
            bool NeedsExactEntry(TypeNode body, TypeNode target, bool returns) =>
                target != SignatureValueTypes.Of(target) && !BirTypeLowering.SamePhysicalSlotType(
                    SupertypeGraph.SubstOwnerTvs(body, ownArguments), target, context.SlotProjection,
                    returnPosition: returns, leftReturnsValue: returns && implementation.ReturnsValue, compareSlotOwners: true);
            // A Kotlin class override inherits the selected declaration's
            // parameter discriminators during signature allocation. Comparing
            // against the unallocated body here would create a new virtual slot.
            bool InheritsParameters() => !slot.IsInterface && slot.NativeMethod == null
                && slot.SelectedReferencedDeclarationId is { } id
                && implementation.Source?.SignatureOverrideDeclarations.OrEmpty().Contains(id) == true
                && DeclarationSignatureIdentity.InheritsParameters(refs, id);
            var needsSignature = rejectNullQuery || fit.Parameters.Contains(Fit.Bridge) || fit.Return == Fit.Bridge
                || slot.SignatureReturn != null && NeedsExactEntry(implementation.Return, descriptorReturn, returns: true)
                || slot.Signature != null && implementation.Parameters.Zip(slot.Signature).Any(pair =>
                    NeedsExactEntry(FunctionSignatureIdentity.SignatureType(pair.First.Type, pair.First.Signature),
                        pair.Second, returns: false)) && !InheritsParameters();
            if (!needsSignature && selectedBody is { IsDefault: false, MethodDefinition: not null } && reimplements
                && slot.Referenced && definition.Base is {} parent
                && (parent.DeclarationAssembly != null || !defs.ContainsKey(parent.Name))
                && !owner.Methods.Any(method => !method.Static && method.Arity == implementation.Arity
                    && method.Parameters.Length == slot.Parameters.Length && HasSlotName(method))
                && context.Physical(parent) is TypeNode.Fqn nativeBase && context.Physical(selectedBody.Owner) is TypeNode.Fqn bodyOwner
                && context.Physical(slot.DescriptorSpec) is TypeNode.Fqn face
                && refs.BindNativeInterfaceSlot(face, SelectedPhysicalInterfaceSlot()) is { } selectedSlot
                && refs.InheritsNativeInterfaceBody(nativeBase, bodyOwner, selectedBody.MethodDefinition, selectedSlot)) return;
            var needsProperty = slot.IsInterface && slot.PropertyAccessor != null && slot.DescriptorMember != implementation.Name
                && (definition.Kind != "class" || reimplements || inheritedDefault);
            var needsInterface = slot.IsInterface && (selectedBody != null
                || implementation.Parameters.Any(parameter => parameter.Signature != null)
                || definition.Kind == "interface" && !implementation.Abstract
                // Implicit name matching need not replace an existing explicit base map,
                // even when the new interface inherits the exact selected slot.
                || definition.Kind == "class" && reimplements && (slot.DescriptorMember != implementation.Name
                    || reintroducesBaseFace)
                || definition.Kind == "class" && inheritedDefault);
            var needsBase = !slot.IsInterface && slot.DescriptorMember != implementation.Name
                && (!slot.Referenced || slot.PropertyAccessor != null && slot.NativeBaseMethod != null);
            BirMethodImpl Descriptor(string local = null)
            {
                var descriptor = SourceImplDescriptor(slot.DescriptorSpec,slot.DescriptorMember,implementation.Arity,
                    slot.Signature ?? slot.Parameters,descriptorReturn,typeParameters,slot.UnitValueReturn,local);
                descriptor.SelectedReferenceMethod = slot.ReferenceMethod;
                BindSelectedLocalSlot(descriptor, slot.SelectedLocal);
                return descriptor;
            }
            if (!needsSignature && definition.Kind == "class" && selectedBody == null && implementation.Source is { } body)
            {
                var native = IsNativeSlotOwner(slot.DescriptorSpec, defs, refs);
                // A Kotlin override can select a native MethodDef through an
                // explicit alias, without a native key on the original edge.
                // Reserve the direct implementation's signature just as for
                // a native override; additional MethodImpls do not own it.
                if (slot.NativeInterfaceMethod != null && slot.SelectedReferenceOverride?.Row != null
                    && slot.AuthoredOwner is { } authoredOwner && refs.IsAliasedOwner(authoredOwner))
                    body.HasNativeOverrideSlot = true;
                // Name/signature reuse can cease after allocation. Keep the
                // actual local MethodDef even for an inherited interface slot
                // or a Kotlin alias emitted only in the reference image.
                var implicitDispatch = !needsProperty && !needsInterface && !needsBase
                    && (slot.ReferenceMethod != null || slot.SelectedLocal != null);
                if (native || implicitDispatch)
                {
                    var descriptor = Descriptor();
                    descriptor.RewriteOwnTypeFieldsInPlace((_, _, type) => context.Physical(type));
                    if (native) DeclarationSignatureIdentity.RecordSelectedPhysicalSlot(body, descriptor, slot.IsInterface);
                    // Signature allocation uses the source ID before publication.
                    // Dispatch needs the same slot on the surviving MethodDef.
                    if (implicitDispatch)
                        (RuntimeMethodDefinitions.IdentityOf(body).ImplicitDispatchSlots ??= []).Add((descriptor, slot.IsInterface));
                }
            }
            if (!needsSignature && !needsProperty && !needsInterface && !needsBase) return;
            // An inherited selection is metadata, not a MethodDef here: even an exact slot needs
            // a real forwarding body rather than a descriptor attached to that temporary header.
            if (!needsSignature && definition.Kind != "interface" && selectedBody == null)
            {
                implementation.SetVirtual();
                var descriptor = Descriptor(slot.SelectedLocal?.DeclarationId);
                if (slot.Signature == null)
                    for (var i=0;i<implementation.Parameters.Length;i++)
                        if (implementation.Parameters[i].Signature is { } discriminator)
                            descriptor.Params.Value[i] = new TypeNode.Mod(false,SupertypeGraph.SubstOwnerTvs(
                                FunctionSignatureIdentity.DeclarationType(discriminator),ownArguments),slot.Parameters[i]);
                var attached = context.Attach(declaration,implementation.Source,descriptor,slot.IsInterface);
                if (!slot.IsInterface)
                    ClrMemberResolution.DischargePendingNativeOverride(implementation.Source,attached,refs);
                if (slot.SelectedLocal?.Source != null)
                    DeclarationSignatureIdentity.RecordSelectedImplementationSlot(implementation.Source,slot.SelectedLocal.Source);
                return;
            }
            // Interfaces implement inherited slots through private-final MethodImpl bodies. Do not
            // replace an authored overridable DIM, or invent a forwarding body for an abstract one.
            if (definition.Kind == "interface" && implementation.Abstract) return;
            implementation.SetVirtual();
            string PhysicalKey(TypeNode type) => SupertypeGraph.TypeKey(nativeMetadata == null
                ? context.Physical(type) : BirTypeLowering.CanonicalPhysicalSlotType(type));
            var bridgeKey = slot.Forwarder(PhysicalKey, definition.Kind == "interface",
                nativeMethodFrame == null ? null : MethodTypeParameterShapeKey(nativeMethodFrame, [], refs.WitnessConstraintKey));
            var forwarding = (bridgeKey, rejectNullQuery);
            // A covariant property getter may already forward this exact body for
            // an interface slot. The class slot remains a distinct MethodImpl, but
            // neither its identical forwarding body nor its CLR PropertyDef is new.
            var bridge = definition.Kind == "class" && !slot.IsInterface && selectedBody == null && !rejectNullQuery
                && slot.PropertyAccessor == "get" && fit.Return == Fit.Bridge
                && fit.Parameters.All(value => value == Fit.Same)
                && implementation.Source is { LocalMethodDefinition: { } target } getter
                && getter.PropertyAssociation.OrDefault() is { } sourceProperty
                    ? covariantForwarders[target].SingleOrDefault(candidate => CanReuseGetter(candidate, sourceProperty))
                    : null;
            bool CanReuseGetter(BirFunctionDeclaration candidate, string association)
            {
                if (candidate.ClrInterfaceSlotBridge.OrDefault() || candidate.ClrFinal.OrDefault()
                    || candidate.PropertyAccessor.OrDefault() != slot.PropertyAccessor
                    || candidate.PropertyName.OrDefault() != slot.IdentityName
                    || candidate.KotlinPropertyAccessorCarrier.OrDefault()?.SourceAssociation.OrDefault() != association
                    || candidate.DotktValueReturn.OrDefault() != slot.UnitValueReturn) return false;
                bool SameType(TypeNode left, TypeNode right, bool returns) =>
                    BirTypeLowering.SamePhysicalSlotType(left, right, context.SlotProjection, returnPosition: returns,
                        leftReturnsValue: returns && slot.UnitValueReturn, compareSlotOwners: true);
                TypeNode ConstraintType(TypeNode type) => ClrMemberResolution.MethodImplComparisonType(context.Physical(type), refs);
                var parameters = slot.Signature ?? slot.Parameters;
                var candidateParameters = candidate.Params.OrEmpty();
                var candidateFrame = candidate.TypeParams.OrEmpty();
                return candidateParameters.Length == parameters.Length
                    && candidateParameters.Select(FunctionSignatureIdentity.SignatureType).Zip(parameters)
                        .All(pair => SameType(pair.First, pair.Second, returns: false))
                    && SameType(candidate.Ret.OrDefault(), descriptorReturn, returns: true)
                    && SameMethodTypeParameterShape(candidateFrame, typeParameters, [], [], ConstraintType)
                    && SameMethodTypeParameterShape(candidateFrame, nativeMethodFrame ?? implementation.TypeParameters, [], [], ConstraintType);
            }
            if (bridge == null && !bridges.TryGetValue(forwarding,out bridge))
            {
                var name = $"dotkt$ovslot${SafeName(slot.IdentityName)}${ordinal++}";
                bridge = selectedBody == null
                    ? BuildBridgeSource(declaration,implementation.Source,slot.Signature ?? slot.Parameters,slot.Return,name,isValue,refs,
                        unitValueReturn:slot.UnitValueReturn,physicalImplementation:true,nativeCursor:context.CursorDemand(declaration))
                    : BuildBridgeSource(declaration,selectedBody,slot.Signature ?? slot.Parameters,slot.Return,name,isValue,refs,
                        unitValueReturn:slot.UnitValueReturn,physicalImplementation:true,nativeCursor:context.CursorDemand(declaration));
                if (slot.SignatureReturn is { } signatureReturn)
                    bridge.Ret = BirGraphValue.CopyType(signatureReturn);
                if (rejectNullQuery)
                {
                    var guard = new BirBranch {
                        Cond = new BirBinaryOperation { Op = "===", Lhs = Local(bridge.Params.Value[0]),
                            Rhs = new BirConstant { Type = new TypeNode.Nullable(new TypeNode.Fqn("kotlin.Any")), Value = new BirLiteral.NullLiteral() } },
                        Body = new IBirStatement[] { Result(Flag(false)) }
                    };
                    bridge.Body = bridge.Body.Value.Prepend<IBirStatement>(new BirIf { Branches = new[] { guard } }).ToArray();
                }
                // The MethodImpl body implements the selected CLR slot, not
                // the source snapshot of the method it forwards to. In
                // particular, that snapshot precedes ref-like admission.
                if (nativeMethodFrame != null)
                    bridge.TypeParams = nativeMethodFrame.Select(parameter => (BirTypeParameter)parameter.DeepClone()).ToArray();
                if (slot.PropertyAccessor == null)
                {
                    RoundtripMetadata.AddSourceMethodIdentity(bridge,slot.IdentityName,implementation.DeclarationId);
                    if (definition.Kind == "interface" && implementation.DeclarationId is {} id) context.ExactSources[bridge] = id;
                }
                bridges[forwarding] = bridge;
                context.Append(declaration,bridge);
                if (slot.PropertyAccessor != null)
                {
                    var association = implementation.Source?.PropertyAssociation.OrDefault() ?? implementation.Header?.PropertyAssociation.OrDefault();
                    if (selectedBody?.IsDefault == true)
                        KotlinPropertyAccessors.MarkExactInterfaceBridgeProperty(bridge,slot.IdentityName,slot.PropertyAccessor,
                            selectedBody.Method.Source?.PropertyAssociation.OrDefault() ?? selectedBody.DeclarationId
                                ?? "inherited-default:" + SupertypeGraph.TypeKey(selectedBody.Owner) + ":" + bridgeKey.Shape);
                    else if (definition.Kind == "interface" || slot.IsInterface && (fit.Return != Fit.Bridge ||
                        slot.SelectedLocal?.Source?.ExistentialCallable == ExistentialCallableRole.Slot))
                        KotlinPropertyAccessors.MarkExactInterfaceBridgeProperty(bridge,slot.IdentityName,slot.PropertyAccessor,association);
                    else KotlinPropertyAccessors.AssociateBridgeProperty(declaration,bridge,slot.IdentityName,
                        slot.PropertyAccessor,association,slot.Parameters,slot.Return);
                    if (definition.Kind == "interface") context.ExactSources[bridge] = association;
                }
            }
            var exact = Descriptor(slot.SelectedLocal?.DeclarationId);
            var linked = context.Attach(declaration,bridge,exact,slot.IsInterface);
            if (definition.Kind == "class" && !context.ReferenceBuild && IsSourceInsertCandidate(slot))
            {
                var erased = new TypeNode[] { InsertIndex, InsertElement };
                var source = selectedBody == null
                    ? BuildBridgeSource(declaration,implementation.Source,erased,slot.Return,"source-insert",isValue,refs,
                        physicalImplementation:true)
                    : BuildBridgeSource(declaration,selectedBody,erased,slot.Return,"source-insert",isValue,refs,
                        physicalImplementation:true);
                if (!context.SourceInserts.TryGetValue(declaration, out var inserts))
                    context.SourceInserts.Add(declaration, inserts = new());
                if (!inserts.Any(old => ReferenceEquals(old.Native, bridge) &&
                    TypeNodeDataEquality.Equal(old.Slot.Owner.Value, exact.Owner.Value)))
                    inserts.Add(new(bridge, exact, source));
            }
            if (!slot.IsInterface)
            {
                var source = implementation.Source;
                ClrMemberResolution.DischargePendingNativeOverride(source, linked, refs);
                if (source?.Override.OrDefault() == true && !ReferenceEquals(source, bridge))
                    (bridgedClassOverrides ??= new(ReferenceEqualityComparer.Instance)).Add(source);
            }
        }
    }

    static bool HasExistingFinalSourceBridge(IBirTypeDeclaration declaration,SelectedSlot slot,BirMethodImpl selected,
        BirTypeParameter[] parameters,FinalSourceContext context)
    {
        foreach (var method in declaration.Methods.OrEmpty().Where(value => value.PhysicalSlotBridge.OrDefault()))
            foreach (var descriptor in (slot.IsInterface ? method.ClrInterfaceImpls : method.ClrBaseImpls).OrEmpty())
                if (descriptor.Owner.OrDefault() is {} owner && descriptor.Arity.Equals(selected.Arity)
                    && descriptor.Params.HasValue && descriptor.Ret.HasValue
                    && ClrMemberResolution.SameSelectedMethodImplDeclaration(descriptor, selected, context.References,
                        id => slot.SelectedLocal?.DeclarationId == id ? slot.SelectedLocal.Source?.LocalMethodDefinition : null)
                    && BirTypeLowering.SamePhysicalSlotType(owner,
                        slot.DescriptorSpec,
                        context.SlotProjection,
                        returnPosition: false)
                    && SameSourceMethodTypeParameterShape(descriptor.TypeParams.OrDefault(),parameters,[],[])
                    && SamePhysicalSignature(descriptor.Params.Value,descriptor.Ret.Value,slot.Signature ?? slot.Parameters,
                        slot.SignatureReturn ?? slot.Return,
                        context.References,context.IsValue,context.HasClassifier)) return true;
        return false;
    }
}
