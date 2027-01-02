using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using OwnerView = NullableRepresentationViews.Owner;
using MethodView = NullableRepresentationViews.Method;

static partial class NullableRepresentationMaterialization
{
    public static IReadOnlyDictionary<string, NullableRepresentationFrame> Apply(IReadOnlyList<BirFileDeclaration> roots,
        ValueTypeOracle isValue, ReferenceMetadataIndex references = null,
        Func<TypeNode.Fqn, bool, NullableRepresentationFrame, TypeNode> argumentHead = null,
        GenericRepresentationPolicy policy = null, IReadOnlyDictionary<string, NullableRepresentationFrame> declaredMethods = null,
        SupertypeGraph.NullableEdgeProjections edgeProjections = null, NullableWitnessDemand witnesses = null,
        IReadOnlyDictionary<FieldDefinitionIdentity, TypeNode> initializerStorage = null)
    {
        var expansions = new Dictionary<string, NullableRepresentationDemand.InlineFrame>(StringComparer.Ordinal);
        var importedMethods = new Dictionary<string, NullableRepresentationFrame>(StringComparer.Ordinal);
        IReadOnlyDictionary<string, NullableRepresentationFrame> importedTypes = references?.Vocabulary.NullableFrames
            ?? new Dictionary<string, NullableRepresentationFrame>(StringComparer.Ordinal);
        void FindCalls(BirGraphValue node)
        {
            if (node is BirAttribute or IBirExecutablePayload) return;
            var referencedDeclaration = node switch {
                BirOverride edge => edge.DeclarationId.OrDefault(),
                BirGraphNode => NullableRepresentationViews.MethodFrameId(node),
                _ => null,
            };
            if (referencedDeclaration is string id && references?.NullableMethodFrame(id) is { } frame)
                importedMethods[id] = frame;
            if (node is BirCallInline && referencedDeclaration is string inline
                && references?.InlineExpansionFrame(inline) is { } expansion)
                expansions[inline] = expansion;
            node.VisitChildren(FindCalls);
        }
        foreach (var root in roots) FindCalls(root);
        var applications = new InnerApplicationFrames(roots, references);
        var inheritedBindings = InheritedMemberOwnerBinding.SelectMergedAbstractObligations(roots);
        var initializers = NullableStorageInitializers.Collect(roots, initializerStorage);
        var constructorRegions = NullableConstructorRegions.Collect(roots, isValue, references, witnesses);
        var demands = NullableRepresentationDemand.Collect(roots, importedTypes, importedMethods, policy, applications,
            declaredMethods, references, witnesses, inheritedBindings, initializers, expansions, constructorRegions);
        if (constructorRegions.Count != 0)
            NullableConstructorRegions.Materialize(demands, constructorRegions,
                edgeProjections?.SourceOrder ?? new InnerApplicationOrder(roots, references));
        if (initializers.Count != 0)
            NullableStorageInitializers.Materialize(demands, initializers,
                edgeProjections?.SourceOrder ?? new InnerApplicationOrder(roots, references));
        var localBindings = NullableRepresentationDemand.BindLocalFunctions(roots);
        var owners = new Dictionary<BirGraphValue, NullableRepresentationFrame>(ReferenceEqualityComparer.Instance);
        var methodFrames = new Dictionary<BirGraphValue, NullableRepresentationFrame>(ReferenceEqualityComparer.Instance);
        foreach (var owner in demands)
        {
            owners.Add(owner.Declaration, owner.Frame);
            foreach (var method in owner.Methods) methodFrames.Add(method.Declaration, method.Frame);
        }
        foreach (var owner in demands)
        {
            RequireCovered(owner.Body.Type, owners[owner.Declaration], owner.View.Name + " (type)");
            foreach (var method in owner.Methods)
            {
                if (!method.CanCaptureOwner)
                    RequireCovered(method.Body.Type, owners[owner.Declaration], owner.View.Name + "." + method.View.Name + " (type)");
                if (method.View.Body == null) RequireCovered(method.Body.Method, method.Frame, owner.View.Name + "." + method.View.Name + " (method)");
            }
        }
        var types = new SpellingOverlay<NullableRepresentationFrame>(importedTypes);
        foreach (var owner in demands.Where(owner => owner.IsTypeDeclaration)) types[owner.View.Name] = owners[owner.Declaration];
        var methods = new Dictionary<string, NullableRepresentationFrame>(importedMethods, StringComparer.Ordinal);
        var dispatchTypes = applications.Project(types, retainPhysicalOrder: true);
        foreach (var owner in demands)
        foreach (var method in owner.Methods)
            if (method.View.Id is string id)
            {
                methods[id] = method.Frame;
                if (method.HasInlineBody) expansions[id] = method.Expansion(owners[owner.Declaration], dispatchTypes, owner.View.Name);
            }
        var calls = new NullableRepresentationDemand.CallFrames(methods, expansions);
        foreach (var root in roots) NullableGenericErasure.PreserveSourceFacts(root, isValue);
        var empty = new NullableRepresentationFrame(0, Array.Empty<int>());
        var applicationTypes = applications.Project(types);
        // A lexical capture can only forward evidence supplied by its
        // enclosing type. Extra storage for its private implementation
        // must be the same in open constructions and closed observations.
        var erasedCaptures = new HashSet<(NullableRepresentationFrame Frame, int Index)>();
        foreach (var scope in demands)
        {
            if (scope.CapturedOwner is not { } parent || scope.View.Node is not BirClassDefinition nested
                || nested.Mods.OrDefault()?.Inner.OrDefault() == true) continue;
            var enclosing = owners[parent.Declaration];
            var application = applicationTypes[scope.View.Name];
            foreach (var index in application.StorageIndices)
            {
                var outer = index - scope.CaptureOffset;
                if ((uint)outer >= (uint)enclosing.SourceArity || enclosing.StorageIndices.Contains(outer)
                    || policy?.NeedsOpenMethodStorage(StorageClassifierBounds(scope.View.Parameters.OrEmpty(),
                        index, "type", null, null, null)) != false) continue;
                erasedCaptures.Add((application, index));
            }
        }
        NullableRepresentationTypes Mapping(NullableRepresentationFrame owner, NullableRepresentationFrame method, string name = null) =>
            new(owner, method, applicationTypes, argumentHead, policy,
                name == null ? owner : dispatchTypes.GetValueOrDefault(name) ?? owner,
                name == null ? owner : applicationTypes.GetValueOrDefault(name) ?? owner,
                name != null && policy?.UsesNativeOwnerSlots(new TypeNode.Fqn(name)) == true, witnesses: witnesses)
                { ErasedCaptures = erasedCaptures };
        NullableRepresentationFrame Lookup(TypeNode.Fqn owner, bool constructor = false)
        {
            if (owner.DeclarationAssembly != null)
                return references?.OwnerRepresentationFrame(owner, constructor);
            return types.GetValueOrDefault(owner.Name) ?? (constructor ? references?.OwnerRepresentationFrame(owner, true) : null);
        }
        NullableRepresentationTypes SelectedMapping(TypeNode.Fqn owner, NullableRepresentationFrame frame,
            NullableRepresentationFrame method, bool constructor = false)
        {
            if (owner.DeclarationAssembly == null) return Mapping(frame, method, owner.Name);
            return new(frame, method, applicationTypes, argumentHead, policy,
                references?.ScopedApplicationFrame(owner, retainPhysicalOrder: true, constructor: constructor) ?? frame,
                references?.ScopedApplicationFrame(owner, constructor: constructor) ?? frame,
                policy?.UsesNativeOwnerSlots(owner) == true);
        }
        var declarations = demands.SelectMany(owner => owner.Methods.Select(method => (owner, method)))
            .Where(pair => pair.method.View.Id != null).ToDictionary(pair => pair.method.View.Id,
                pair => Mapping(pair.owner.Frame, pair.method.Frame, pair.owner.View.Name), StringComparer.Ordinal);
        var locals = new Dictionary<BirGraphValue, NullableRepresentationTypes>(ReferenceEqualityComparer.Instance);
        foreach (var owner in demands)
            foreach (var method in owner.Methods.Where(method => method.IsLocal))
                locals.Add(method.Declaration, Mapping(owner.Frame, method.Frame, owner.Declaration is BirFileDeclaration ? null : owner.View.Name));
        foreach (var (id, frame) in importedMethods)
            if (!declarations.ContainsKey(id) && references?.SelectedReferenceMemberOwner(id) is { } selectedOwner)
            {
                var ownerFrame = Lookup(selectedOwner) ?? references.SelectedOrdinaryOwnerFrame(selectedOwner) ?? empty;
                declarations[id] = SelectedMapping(selectedOwner, ownerFrame, frame);
            }
        var constructors = new Dictionary<BirGraphValue, NullableRepresentationTypes>(ReferenceEqualityComparer.Instance);
        foreach (var owner in demands)
            foreach (var constructor in owner.View.Constructors)
            {
                var target = constructor.ThisArgs.HasValue
                    ? Mapping(owner.Frame, empty, owner.View.Name)
                    : owner.View.Base is TypeNode.Fqn baseType && Lookup(baseType, constructor: true) is { } baseFrame
                        ? SelectedMapping(baseType, baseFrame, empty, constructor: true) : null;
                constructors.Add(constructor, target);
            }
        NullableRepresentationTypes DeclarationMapping(BirGraphValue use, bool openMember = false)
        {
            if (use is BirInlineCapture { SharedCellTypeParams.HasValue: true, SharedCellType.HasValue: true, SharedCellType.Value: TypeNode.Fqn cell })
                return Mapping(types[cell.Name], empty);
            if (localBindings.TryGetValue(use, out var local)) return locals[local];
            if (constructors.TryGetValue(use, out var constructor)) return constructor;
            var ownerType = SelectedOwner(use);
            if (inheritedBindings.TryGetValue(use, out var obligation) && ownerType is TypeNode.Fqn inheritedOwner
                && Lookup(inheritedOwner) is { } inheritedFrame)
                return SelectedMapping(inheritedOwner, inheritedFrame, methodFrames[obligation]);
            var frameId = NullableRepresentationViews.MethodFrameId(use);
            if (frameId is string id && declarations.TryGetValue(id, out var selected))
                return !openMember && ownerType is TypeNode.Fqn descriptor && Lookup(descriptor) is { } frame
                    ? SelectedMapping(descriptor, frame, selected.MethodFrame) : selected;
            if (frameId is string referencedId
                && references?.SelectedReferenceMemberOwner(referencedId) is { } target)
            {
                var targetFrame = Lookup(target) ?? references.SelectedOrdinaryOwnerFrame(target);
                return SelectedMapping(target, targetFrame, references.NullableMethodFrame(referencedId));
            }
            if (use is BirNew && ownerType is TypeNode.Fqn constructed && references != null
                && references.OwnerRepresentationFrame(constructed, constructor: true) is { } constructionFrame)
                return SelectedMapping(constructed, constructionFrame, empty, constructor: true);
            return ownerType is TypeNode.Fqn owner && Lookup(owner) is { } ownerFrame
                ? SelectedMapping(owner, ownerFrame, null) : null;
        }
        var captures = new List<(BirTypeParameter Destination, BirGraphValue Declaration, int Slot)>();
        var helpers = new List<(OwnerView Owner, BirFunctionDeclaration Method, NullableRepresentationFrame Frame)>();
        var finishStorage = new List<Action>();
        foreach (var owner in demands)
        {
            var view = owner.View;
            var frame = owners[owner.Declaration];
            var mapping = Mapping(frame, empty, view.Name);
            // The capture is rewritten before the enclosing declaration's physical parameter rows exist.
            Action<BirTypeParameter, TypeNode.Tv> CaptureIn(BirGraphValue method) => (destination, actual) =>
                captures.Add((destination, actual.Scope == "type" ? view.Node : method, actual.I));
            try
            {
                PreserveCompanionSourceBounds(view.Node, frame, owner: true);
                PreserveEdges(view, mapping, owner.IsTypeDeclaration ? edgeProjections : null);
                foreach (var field in view.Fields) PreserveValueFact(field, mapping, mapping.IsNativeField(field));
                foreach (var constructor in view.Constructors)
                    foreach (var parameter in constructor.Params.OrEmpty()) PreserveValueFact(parameter, mapping);
                foreach (var property in view.Properties)
                {
                    var association = property.PropertyAssociation.OrDefault();
                    var accessor = owner.Methods.FirstOrDefault(method => association != null
                        && method.View.Function?.PropertyAssociation.OrDefault() == association
                        && method.View.Function?.PropertyAccessor.OrDefault() == "get")
                        ?? owner.Methods.FirstOrDefault(method => association != null && method.View.Function?.PropertyAssociation.OrDefault() == association);
                    var propertyMapping = accessor == null ? mapping : Mapping(frame, methodFrames[accessor.Declaration], view.Name);
                    PreserveValueFact(property, propertyMapping);
                    Rewrite(property, propertyMapping, calls, DeclarationMapping, captureStorage: CaptureIn(accessor?.Declaration));
                }
                Rewrite(view.Node, mapping, calls, DeclarationMapping, skipChild: child => child is
                    IBirTypeDeclaration or BirRefTypeDeclaration or BirFunctionDeclaration or BirPropertyDeclaration
                    or BirInheritedDefaultMethod or BirInheritedDefaultAccessor or BirInheritedClassMethod, captureStorage: CaptureIn(null));
                foreach (var method in owner.Methods)
                {
                    var methodFrame = methodFrames[method.Declaration];
                    var methodMapping = Mapping(frame, methodFrame, view.Name);
                    // The method positions still identify source arguments. Its
                    // owner-variable bounds now refer to the expanded CLR binder.
                    if (frame.RequiresMetadata && method.View.Function is {} original &&
                        original.OwnerDependentSourceSlots is {} upperSlots)
                        original.OwnerDependentSourceSlots = upperSlots.ToDictionary(p => p.Key,
                            p => p.Value.Select(frame.SourcePosition).ToArray());
                    if (methodFrame.RequiresMetadata && method.View.Function is { } function
                        && function.FakeOverride.OrDefault() && !function.DeclarationId.HasValue)
                    {
                        RoundtripMetadata.PublishInheritedMethod(function, view.Name,
                            RoundtripMetadata.SelectedOverrideIds(function), allocate: true);
                        function.DeclarationSourceName = function.Name;
                        function.Generated = true;
                    }
                    if (!method.View.Inherited) PreserveCompanionSourceBounds(method.Declaration, methodFrame, owner: false);
                    foreach (var parameter in method.View.ValueParameters) PreserveValueFact(parameter, methodMapping);
                    if (method.View.Return is { } result && result != methodMapping.Slot(result)) method.View.SetReturnFact(result);
                    if (method.View.Inherited)
                    {
                        PreserveCompanionSourceBounds(method.Implementation, methodFrame, owner: false);
                        RewriteInheritedSignature(method.View, methodMapping, calls, DeclarationMapping, CaptureIn(method.Implementation));
                        var implementation = DeclarationMapping(method.Implementation);
                        RewriteImplementation(method.Implementation,
                            implementation == null ? null : Mapping(implementation.OwnerFrame, methodFrame), methodMapping);
                        AppendParameters(method.Implementation, methodFrame, policy: policy);
                        method.Implementation.Arity = methodFrame.PhysicalArity;
                        continue;
                    }
                    var split = method.Body.Missing("type", frame).Any() || method.Body.Missing("method", methodFrame).Any();
                    var entry = method.View.Function;
                    BirFunctionDeclaration source = null;
                    if (split)
                    {
                        // Move the bound body to its terminal helper. Local declarations and
                        // uses are already keyed by node identity; clone only the signature.
                        var body = entry.Body;
                        entry.Body = Array.Empty<IBirStatement>();
                        source = (BirFunctionDeclaration)entry.DeepClone();
                        source.Body = body;
                    }
                    Rewrite(entry, methodMapping, calls, DeclarationMapping, captureStorage: CaptureIn(entry));
                    AppendParameters(entry, methodFrame, policy: policy, enclosingParameters: view.Parameters.OrDefault(), enclosingFrame: frame);
                    if (methodFrame.RequiresMetadata) entry.NullableRepresentationFrame = methodFrame;
                    if (entry.LocalBodyEntry is { } local) entry.LocalBodyEntry = local with { Frame = methodFrame };
                    if (split) NullableBodyDispatch.Build(view, source, entry, methodMapping, method.Body, (helper, helperFrame) => {
                        PreserveCompanionSourceBounds(helper, helperFrame, owner: false);
                        Rewrite(helper, Mapping(frame, helperFrame, view.Name), calls, DeclarationMapping, captureStorage: CaptureIn(helper));
                        AppendParameters(helper, helperFrame, policy: policy, bodyOnlyStorage: true,
                            enclosingParameters: view.Parameters.OrDefault(), enclosingFrame: frame);
                        helper.NullableRepresentationFrame = helperFrame;
                        if (entry.DeclarationId.OrDefault() is { } origin)
                            witnesses?.BindBody(helper.DeclarationId.Value, origin);
                        helpers.Add((view, helper, helperFrame));
                    }, references, finishStorage.Add);
                }
                AppendParameters(view.Node, frame, "type", policy);
                if (owner.CapturedOwner != null && view.Node is BirClassDefinition captured)
                {
                    captured.OuterTypeParamCount = owners[owner.CapturedOwner.Declaration].PhysicalArity;
                    captured.OuterTypeParamOffset = default;
                }
                if (frame.RequiresMetadata) view.Facts = (view.Facts ?? SourceTypeFacts.Empty).MergeNullableFrame(frame);
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException)
            { throw new InvalidOperationException("Nullable owner " + view.Name + ": " + error.Message, error); }
        }
        ForwardStorageProofs(demands, methodFrames, owners, localBindings, inheritedBindings, helpers, applicationTypes, roots, references, policy);
        foreach (var finish in finishStorage) finish();
        foreach (var (destination, declaration, slot) in captures)
        {
            var actual = (BirTypeParameter)NullableRepresentationViews.TypeParameters(declaration).Value[slot].DeepClone();
            destination.Constraints = actual.Constraints;
            destination.ErasedInnerConstraints = actual.ErasedInnerConstraints;
        }
        return methods;
    }

    static TypeNode SelectedOwner(BirGraphValue node) => node switch {
        BirNew value => value.Type.OrDefault(),
        BirCallStatic value => value.OwnerType.OrDefault() ?? value.Owner.OrDefault(),
        BirCallInstance value => value.OwnerType.OrDefault(), BirFieldGet value => value.OwnerType.OrDefault(),
        BirStaticFieldGet value => value.OwnerType.OrDefault(), BirSetField value => value.OwnerType.OrDefault(),
        BirFieldSetExpression value => value.OwnerType.OrDefault(), BirStaticFieldSet value => value.OwnerType.OrDefault(),
        BirLateinitGet value => value.OwnerType.OrDefault(), BirNewBoundDelegate value => value.OwnerType.OrDefault(),
        BirCallInline value => value.Owner.OrDefault(),
        BirInheritedImplementation value => value.Owner.OrDefault(), _ => null,
    };

    static void RewriteInheritedSignature(MethodView method, NullableRepresentationTypes mapping,
        NullableRepresentationDemand.CallFrames methods, DescriptorMapping declarationMapping,
        Action<BirTypeParameter, TypeNode.Tv> captureStorage)
    {
        var parameters = method.SignatureParameters.Select(mapping.Slot).ToArray();
        switch (method.Node) {
            case BirInheritedDefaultMethod target: if (target.Params.HasValue) target.Params = parameters; break;
            case BirInheritedDefaultAccessor target: if (target.Params.HasValue) target.Params = parameters; break;
            case BirInheritedClassMethod target:
                foreach (var parameter in target.Params.OrEmpty()) Rewrite(parameter, mapping, methods, declarationMapping, captureStorage: captureStorage);
                break;
        }
        if (method.Return != null) method.Return = mapping.Slot(method.Return);
    }

    static void PreserveValueFact(BirGraphValue node, NullableRepresentationTypes mapping, bool native = false)
    {
        var source = node switch { BirParameter value => value.Type.OrDefault(), BirFieldDeclaration value => value.Type.OrDefault(),
            BirPropertyDeclaration value => value.Type.OrDefault(), _ => null };
        if (source == null || source == (native ? mapping.Argument(source) : mapping.Slot(source))) return;
        switch (node) {
            case BirParameter target: if (!target.NullableGeneric.HasValue) target.NullableGeneric = source; break;
            case BirFieldDeclaration target: if (!target.NullableGeneric.HasValue) target.NullableGeneric = source; break;
            case BirPropertyDeclaration target: if (!target.NullableGeneric.HasValue) target.NullableGeneric = source; break;
        }
    }

    static void PreserveCompanionSourceBounds(BirGraphValue node, NullableRepresentationFrame frame, bool owner)
    {
        if (!frame.RequiresMetadata) return;
        var parameters = NullableRepresentationViews.TypeParameters(node).Value;
        var bounds = Enumerable.Range(0, frame.SourceArity).ToDictionary(index => index, index => parameters[index].Constraints.OrEmpty());
        if (owner) NullableRepresentationViews.SetTypeFacts(node, (NullableRepresentationViews.TypeFacts(node) ?? SourceTypeFacts.Empty).Merge(bounds));
        else NullableRepresentationViews.SetBoundsFacts(node,
            NullableRepresentationViews.BoundsFacts(node) is { } saved ? saved.Merge(bounds) : new SourceBoundsSnapshot(bounds));
    }

    static void PreserveEdges(OwnerView owner, NullableRepresentationTypes mapping,
        SupertypeGraph.NullableEdgeProjections edgeProjections)
    {
        var bounds = owner.Parameters.OrEmpty().Select((parameter, index) => (parameter, index))
            .Where(pair => pair.parameter.Constraints.HasValue && pair.parameter.Constraints.Value.Any(type => mapping.Slot(type) != type))
            .ToDictionary(pair => pair.index, pair => pair.parameter.Constraints.Value);
        bool Projected(TypeNode edge)
        {
            var physical = mapping.Slot(edge);
            if (physical == edge) return false;
            if (edgeProjections != null && edge is TypeNode.Fqn source && physical is TypeNode.Fqn target)
                edgeProjections.Record(owner.Name, source, target);
            return true;
        }
        var baseType = owner.Base is { } edge && Projected(edge) ? edge : null;
        var prior = owner.Facts ?? SourceTypeFacts.Empty;
        var current = prior.Merge(baseType, owner.Interfaces, bounds, Projected);
        if (prior != current) owner.Facts = current;
    }
}
