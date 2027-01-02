using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using RepresentationRole = DotKt.Bir.NullableRepresentationFrame.Role;
using OwnerView = NullableRepresentationViews.Owner;
using MethodView = NullableRepresentationViews.Method;

static partial class NullableRepresentationDemand
{
    internal sealed record SourceMethodDemand(MethodView View, Variables Signature, Variables Body, bool IsLocal = false)
    {
        internal BirGraphValue Declaration => View.Node;
        internal BirInheritedImplementation Implementation => View.Implementation;
        // A declared method can derive a body-only representation from its
        // enclosing binder when invoked. Its uses do not shape the TypeDef.
        internal bool CanCaptureOwner => !IsLocal && View.Body != null
            && !View.Function.PayloadLift.OrDefault() && (!HasInlineBody || !View.Function.Static.OrDefault());
        internal BirTypeParameter[] TypeParameters => View.Parameters.OrEmpty();
        internal bool OwnsBodyFrame => IsLocal || !View.HasDispatchContract;
        internal bool HasInlineBody => !IsLocal && View.Function?.Mods.OrDefault()?.Inline.OrDefault() == true;
        // A call may expand the selected payload or invoke a MethodDef.
        // Only an expansion can consume the additional operands of this body.
        internal NullableRepresentationFrame Frame => Layout(false);
        internal InlineFrame Expansion(NullableRepresentationFrame owner,
            IReadOnlyDictionary<string, NullableRepresentationFrame> dispatch, string name)
        {
            var method = Layout(true);
            var captures = Body.Missing("type", owner).ToArray();
            if (captures.Length == 0) return new(method, false);
            var combined = NullableBodyDispatch.BodyFrame(method.Concat(owner),
                captures.Select(slot => (method.SourceArity + slot.SourceIndex, slot.Representation)));
            return new(NullableBodyDispatch.ForExpansion(combined, method.SourceArity, owner, dispatch[name]), true);
        }
        NullableRepresentationFrame Layout(bool expansion)
        {
            bool Carries(int index, RepresentationRole role)
            {
                if (expansion || IsLocal) return true;
                if (!OwnsBodyFrame) return false;
                if (View.IsImplementationOnly) return true;
                if (role == RepresentationRole.NonNullElement)
                    return !Signature.For("method", RepresentationRole.NonNull).Contains(index)
                        || !Signature.For("method", RepresentationRole.Element).Contains(index);
                return !BodyDispatchRole(role);
            }
            IEnumerable<int> Indices(RepresentationRole role) => Signature.For("method", role)
                .Concat(Body.For("method", role).Where(i => Carries(i, role))).Distinct().OrderBy(index => index);
            return new(TypeParameters.Length, Indices(RepresentationRole.Nullable),
                storageIndices: Indices(RepresentationRole.Storage), nullableStorageIndices: Indices(RepresentationRole.NullableStorage),
                elementIndices: Indices(RepresentationRole.Element), nullableElementIndices: Indices(RepresentationRole.NullableElement),
                nonNullElementIndices: Indices(RepresentationRole.NonNullElement), nonNullIndices: Indices(RepresentationRole.NonNull));
        }
    }

    internal sealed record InlineFrame(NullableRepresentationFrame Frame, bool CapturesDispatch);

    internal sealed class CallFrames(IReadOnlyDictionary<string, NullableRepresentationFrame> declarations,
        IReadOnlyDictionary<string, InlineFrame> expansions)
    {
        internal NullableRepresentationFrame Select(BirGraphValue use, string id, ref TypeNode[] arguments)
        {
            if (use is not BirCallInline call || !expansions.TryGetValue(id, out var payload))
                return declarations.GetValueOrDefault(id);
            if (payload.CapturesDispatch)
                arguments = [.. arguments ?? [], .. call.Recvs.Value.DispatchTypeArgs.OrEmpty()];
            return payload.Frame;
        }
    }

    static bool BodyDispatchRole(RepresentationRole role) => role is RepresentationRole.Nullable
        or RepresentationRole.Storage or RepresentationRole.NullableStorage
        or RepresentationRole.Element or RepresentationRole.NullableElement;

    static bool HasKotlinArraySignature(MethodView method, GenericRepresentationPolicy policy) =>
        method.Function is { } function && !function._physicalDeclarationSignature.OrDefault()
        && policy?.HasNativeMethodSignature(function) != true;

    internal sealed record SourceOwnerDemand(OwnerView View, Variables Signature, Variables Body, List<SourceMethodDemand> Methods)
    {
        internal BirGraphValue Declaration => View.Node;
        internal bool IsTypeDeclaration => View.IsRefCell || View.Kind != null;
        internal SourceOwnerDemand CapturedOwner { get; set; }
        internal int CaptureOffset { get; set; }
        internal NullableRepresentationFrame Frame {
            get {
                var enclosing = CapturedOwner?.Frame;
                IEnumerable<int> Indices(RepresentationRole role) => Signature.For("type", role).Concat(Body.For("type", role))
                    .Concat(Methods.SelectMany(method => BodyDispatchRole(role) && method.CanCaptureOwner
                        ? method.Signature.For("type", role)
                        : method.Signature.For("type", role).Concat(method.Body.For("type", role))))
                    .Concat(enclosing?.Companions.Where(slot => slot.Representation == role)
                        .Select(slot => CaptureOffset + slot.SourceIndex) ?? Enumerable.Empty<int>())
                    .Distinct().OrderBy(index => index);
                var frame = new NullableRepresentationFrame(View.Parameters.OrEmpty().Length, Indices(RepresentationRole.Nullable),
                    storageIndices: Indices(RepresentationRole.Storage), nullableStorageIndices: Indices(RepresentationRole.NullableStorage),
                    elementIndices: Indices(RepresentationRole.Element), nullableElementIndices: Indices(RepresentationRole.NullableElement),
                    nonNullElementIndices: Indices(RepresentationRole.NonNullElement), nonNullIndices: Indices(RepresentationRole.NonNull));
                return enclosing == null ? frame : frame.WithEnclosingPrefix(enclosing, CaptureOffset);
            }
        }
    }

    public static IReadOnlyList<SourceOwnerDemand> Collect(IReadOnlyList<BirFileDeclaration> roots,
        IReadOnlyDictionary<string, NullableRepresentationFrame> referencedTypes = null,
        IReadOnlyDictionary<string, NullableRepresentationFrame> referencedMethods = null,
        GenericRepresentationPolicy policy = null, InnerApplicationFrames applicationFrames = null,
        IReadOnlyDictionary<string, NullableRepresentationFrame> declaredMethods = null, ReferenceMetadataIndex references = null,
        NullableWitnessDemand witnesses = null, IReadOnlyDictionary<BirGraphValue, BirFunctionDeclaration> inheritedBindings = null,
        IReadOnlyDictionary<BirGraphValue, NullableStorageInitializers.Plan> initializers = null,
        IReadOnlyDictionary<string, InlineFrame> importedExpansions = null,
        IReadOnlyDictionary<BirConstructor, NullableConstructorRegions.Plan[]> constructorRegions = null)
    {
        var localBindings = BindLocalFunctions(roots);
        var inheritedTargets = inheritedBindings?.Values.ToHashSet<BirGraphValue>(ReferenceEqualityComparer.Instance);
        var owners = NullableRepresentationViews.Owners(roots)
            .Select(view => new SourceOwnerDemand(view, new(), new(), [])).ToList();
        var declarations = owners.Where(owner => owner.IsTypeDeclaration).ToDictionary(owner => owner.View.Name, StringComparer.Ordinal);
        // A file's method array can carry a lift belonging to a Kotlin
        // type. Read its stated lexical frame without moving the method.
        SourceOwnerDemand LexicalOwner(SourceOwnerDemand container, BirFunctionDeclaration method) =>
            container.Declaration is BirFileDeclaration && method.SemanticOwner.OrDefault() is string semantic
            && semantic != container.View.Name && declarations.TryGetValue(semantic, out var target) ? target : container;
        void DiscoverLocals(BirGraphValue node, SourceOwnerDemand owner)
        {
            if (node is BirAttribute or IBirExecutablePayload) return;
            if (node is BirLocalFunction { Decl.HasValue: true } local)
                owner.Methods.Add(new SourceMethodDemand(new MethodView(local.Decl.Value), new(), new(), IsLocal: true));
            node.VisitChildren(child => DiscoverLocals(child, owner));
        }
        foreach (var owner in owners)
        {
            foreach (var method in owner.View.Methods.OrEmpty())
                LexicalOwner(owner, method).Methods.Add(new SourceMethodDemand(new MethodView(method), new(), new()));
            owner.Methods.AddRange(owner.View.Inherited.Select(method => new SourceMethodDemand(method, new(), new())));
        }
        // A bound alias has no runtime TypeDef of its own. A rule-3 helper's
        // explicit receiver consumes the binding's selected ordinary argument.
        // Its projected role is declaration evidence, not a demand of the body.
        if (policy != null)
            foreach (var owner in declarations.Values)
            {
                if (owner.Declaration is not BirClassDefinition declaration) continue;
                var head = new TypeNode.Fqn(owner.View.Name);
                var role = policy.ApplicationRole(head, RepresentationRole.Ordinary);
                if (role == RepresentationRole.Ordinary
                    || !owner.View.Methods.OrEmpty().Any(method => AliasHelperHoist.HasSourceReceiver(declaration, head.Name, method)))
                    continue;
                for (var index = 0; index < owner.View.Parameters.OrEmpty().Length; index++)
                    owner.Signature.Add(new TypeNode.Tv("type", index), role);
            }
        foreach (var owner in owners)
            owner.View.Node.VisitChildren(child => {
                if (child is not (IBirTypeDeclaration or BirRefTypeDeclaration))
                    DiscoverLocals(child, child is BirFunctionDeclaration method ? LexicalOwner(owner, method) : owner);
            });
        // A native interface has one physical argument for this source variable.
        // Publish the joint storage demand on the implementing declaration so an
        // open construction can forward it even when the caller has no value operand.
        if (policy != null)
            foreach (var owner in declarations.Values)
                foreach (var iface in owner.View.Interfaces.OfType<TypeNode.Fqn>())
                {
                    if (!policy.UsesNativeSupertypeSlots(iface)) continue;
                    BirGraphNameFields.VisitTypeNodes(iface, node => {
                        if (node is not TypeNode.Fqn { Args: { Length: > 0 } args } application ||
                            !policy.UsesNativeSupertypeSlots(application)) return;
                        foreach (var tv in args.OfType<TypeNode.Tv>().Where(v => v.Scope == "type"))
                        {
                            var bounds = owner.View.Parameters.Value[tv.I].Constraints.OrEmpty().OfType<TypeNode.Fqn>()
                                .Select(policy.StorageConstraint).Where(bound => bound != null).ToArray();
                            if (policy.HasJointStorageBounds(bounds, nativeApplication: true)) owner.Signature.Add(tv, RepresentationRole.Storage);
                        }
                    });
                }
        // Share an ordinary argument with its native superinterface, but do not force
        // that representation onto a Kotlin value slot. An empty marker has no such slot.
        if (policy != null)
            foreach (var owner in declarations.Values.Where(o => policy.OwnsValueSlots(new TypeNode.Fqn(o.View.Name))))
            {
                var native = owner.View.Interfaces.OfType<TypeNode.Fqn>()
                    .SelectMany(policy.NominalSupertypeInputs).ToHashSet();
                if (native.Count == 0) continue;
                // An opaque scalar or open T? is an object slot. Only a retained T uses
                // the declaration's own physical storage argument. Inherited slots
                // depend on their declaring interface's frame, not a new local slot.
                void ValueSlot(TypeNode slot)
                {
                    if (slot is TypeNode.Tv { Scope: "type" } value && native.Contains(value.I))
                        owner.Signature.Add(value, RepresentationRole.Storage);
                }
                foreach (var method in owner.View.Methods.OrEmpty())
                {
                    if (method.Static.OrDefault() || method.FakeOverride.OrDefault()
                        || policy.HasNativeMethodSignature(method)) continue;
                    ValueSlot(method.Ret.OrDefault());
                    foreach (var p in method.Params.OrEmpty()) ValueSlot(p.Type.OrDefault());
                }
            }
        foreach (var owner in owners)
        {
            var captured = owner.View.CaptureCount;
            if (captured == 0 || owner.View.SemanticOwner is not string parentName || !declarations.TryGetValue(parentName, out var parent)) continue;
            var offset = owner.View.CaptureOffset;
            if (captured != parent.View.Parameters.OrEmpty().Length || offset < 0 || offset + captured > owner.View.Parameters.OrEmpty().Length)
                throw new InvalidOperationException("Semantic owner capture does not match source generic frame");
            owner.CapturedOwner = parent;
            owner.CaptureOffset = offset;
        }
        foreach (var owner in owners)
        {
            var seen = new HashSet<BirGraphValue>(ReferenceEqualityComparer.Instance);
            for (var cursor = owner; cursor != null; cursor = cursor.CapturedOwner)
                if (!seen.Add(cursor.Declaration)) throw new InvalidOperationException("Cyclic semantic owner capture");
        }
        foreach (var owner in owners)
        foreach (var method in owner.Methods.Where(method => !method.IsLocal))
        {
            if (method.View.Overrides.Length == 0 && method.View.OwnsValueSlots(policy))
                for (var index = 0; index < method.TypeParameters.Length; index++)
                    // A caller can forward a declared proof even when the
                    // method supplies no value of that type and never calls an override.
                    if (method.TypeParameters[index].Constraints.OrEmpty().Any(c => c is TypeNode.Tv { Scope: "type" })
                        || policy.NeedsOpenMethodStorage(NullableRepresentationMaterialization.StorageClassifierBounds(
                            method.TypeParameters, index, "method", null, owner.View.Parameters.OrEmpty(), null)))
                        method.Signature.Add(new TypeNode.Tv("method", index), RepresentationRole.Storage);
            // A boxed nullable argument cannot supply the classifier of T & Any
            // as a generic argument. Its selected witness must be present even
            // before a replacement inline body first forwards a qualified T.
            foreach (var index in witnesses?.PublishedReified(method.View.Id) ?? [])
            {
                method.Signature.Add(new TypeNode.Tv("method", index), RepresentationRole.NonNull);
                method.Signature.Add(new TypeNode.Tv("method", index), RepresentationRole.Element);
            }
            if (method.View.Id is string id && declaredMethods?.GetValueOrDefault(id) is { } declared)
            {
                if (declared.SourceArity != method.TypeParameters.Length)
                    throw new InvalidOperationException("Published method frame has a different source arity");
                foreach (var slot in declared.Companions) method.Signature.Add(new TypeNode.Tv("method", slot.SourceIndex), slot.Representation);
            }
            if (HasKotlinArraySignature(method.View, policy) && method.View.Overrides.Length == 0
                && !method.View.Function.Override.OrDefault())
            {
                foreach (var parameter in method.View.ValueParameters)
                    DemandDeclaredMethodArrayElements(parameter.KotlinType.OrDefault() ?? parameter.Type.OrDefault(), method.Signature);
                DemandDeclaredMethodArrayElements(method.View.SourceReturn ?? method.View.Return, method.Signature);
            }
        }
        bool changed;
        do
        {
            var expansions = new Dictionary<string, InlineFrame>(importedExpansions
                ?? new Dictionary<string, InlineFrame>(), StringComparer.Ordinal);
            var types = new SpellingOverlay<NullableRepresentationFrame>(referencedTypes);
            var methods = new Dictionary<string, NullableRepresentationFrame>(referencedMethods
                ?? new Dictionary<string, NullableRepresentationFrame>(), StringComparer.Ordinal);
            foreach (var owner in owners)
                if (owner.IsTypeDeclaration) types[owner.View.Name] = owner.Frame;
            var dispatch = applicationFrames?.Project(types, retainPhysicalOrder: true) ?? types;
            foreach (var owner in owners)
            {
                var ownerFrame = owner.Frame;
                foreach (var method in owner.Methods)
                    if (method.View.Id is string id)
                    {
                        methods[id] = method.Frame;
                        if (method.HasInlineBody) expansions[id] = method.Expansion(ownerFrame, dispatch, owner.View.Name);
                    }
            }
            var calls = new CallFrames(methods, expansions);
            var occurrenceFrames = new Dictionary<BirGraphValue, NullableRepresentationFrame>(ReferenceEqualityComparer.Instance);
            foreach (var method in owners.SelectMany(owner => owner.Methods))
                if (method.IsLocal || inheritedTargets?.Contains(method.Declaration) == true)
                    occurrenceFrames.Add(method.Declaration, method.Frame);
            var selectedFrames = new Dictionary<BirGraphValue, NullableRepresentationFrame>(ReferenceEqualityComparer.Instance);
            foreach (var (use, declaration) in localBindings) selectedFrames.Add(use, occurrenceFrames[declaration]);
            if (inheritedBindings != null)
                foreach (var (use, declaration) in inheritedBindings) selectedFrames.Add(use, occurrenceFrames[declaration]);
            var typeFrames = applicationFrames?.Project(types) ?? types;
            NullableRepresentationFrame Frame(TypeNode.Fqn owner) => owner.DeclarationAssembly == null
                ? typeFrames.GetValueOrDefault(owner.Name) : references?.ScopedApplicationFrame(owner);
            var before = Count(owners);
            foreach (var owner in owners)
            {
                void Type(TypeNode value, Variables target, bool argument = false) { if (value != null) Visit(value, argument, target, Frame, policy); }
                void Graph(BirGraphValue value, Variables target, bool initializerContext = false)
                {
                    if (value != null) Scan(value, target, Frame, calls, selectedFrames, policy, witnesses, initializerContext ? initializers : null);
                }
                Type(owner.View.Base, owner.Signature);
                foreach (var edge in owner.View.Interfaces) Type(edge, owner.Signature);
                foreach (var parameter in owner.View.Parameters.OrEmpty()) Graph(parameter, owner.Signature);
                if (owner.Declaration is BirRefTypeDeclaration cell)
                {
                    if (policy?.OwnsValueSlots(new TypeNode.Fqn(owner.View.Name)) == true && !policy.IsNativeField(cell) && cell.Elem.OrDefault() is TypeNode.Tv variable)
                        owner.Signature.Add(variable, RepresentationRole.Storage);
                    Type(cell.Elem.OrDefault(), owner.Signature, policy?.IsNativeField(cell) == true);
                }
                foreach (var slot in owner.View.Fields.Cast<BirGraphValue>().Concat(owner.View.Properties))
                {
                    var (type, initializer) = slot switch {
                        BirFieldDeclaration field => (field.Type.OrDefault(), field.Init.OrDefault()),
                        BirPropertyDeclaration property => (property.Type.OrDefault(), (IBirExpression)null),
                        _ => throw new InvalidOperationException(),
                    };
                    if (policy?.OwnsValueSlots(new TypeNode.Fqn(owner.View.Name)) == true && !policy.IsNativeField(slot) && type is TypeNode.Tv variable)
                        owner.Signature.Add(variable, RepresentationRole.Storage);
                    Type(type, owner.Signature, policy?.IsNativeField(slot) == true);
                    Graph((BirGraphValue)initializer, owner.Body, initializerContext: true);
                }
                foreach (var constructor in owner.View.Constructors)
                {
                    foreach (var parameter in constructor.Params.OrEmpty()) Graph(parameter, owner.Signature);
                    foreach (var binding in constructor.DelegationBindings.OrEmpty()) Graph(binding, owner.Body);
                    foreach (var statement in constructor.PreStmts.OrEmpty()) Graph((BirGraphValue)statement, owner.Body, initializerContext: true);
                    foreach (var argument in constructor.ThisArgs.OrEmpty().Concat(constructor.BaseArgs.OrEmpty()))
                        Graph((BirGraphValue)argument, owner.Body);
                    var body = constructor.Body.OrEmpty();
                    var next = 0;
                    if (constructorRegions?.TryGetValue(constructor, out var regions) == true)
                        foreach (var region in regions)
                        {
                            for (; next < region.First; next++)
                                Graph((BirGraphValue)body[next], owner.Body, initializerContext: true);
                            foreach (var statement in region.Statements) Graph((BirGraphValue)statement, region.Demand);
                            if (!region.Demand.CanOutline) region.Demand.CopyTo(owner.Body);
                            next = region.End;
                        }
                    for (; next < body.Length; next++)
                        Graph((BirGraphValue)body[next], owner.Body, initializerContext: true);
                }
                foreach (var method in owner.Methods)
                {
                    if (HasKotlinArraySignature(method.View, policy))
                        foreach (var edge in method.View.Overrides)
                            if (edge.DeclarationId.OrDefault() is string id && methods.TryGetValue(id, out var inherited))
                                // A covariant return can expose a more specific array type
                                // without changing the selected virtual calling convention.
                                foreach (var slot in inherited.Companions)
                                    if (slot.Representation is RepresentationRole.Element or RepresentationRole.NullableElement
                                        or RepresentationRole.NonNullElement)
                                        method.Signature.Add(new TypeNode.Tv("method", slot.SourceIndex), slot.Representation);
                    if (method.View.Function is { } factory && factory.Attrs.OrEmpty().Any(attribute =>
                            attribute.Attr.OrDefault() is TypeNode.Fqn { Name: "kotlin.clr.ClrArrayFactory" })
                        && method.View.Return is TypeNode.Array resultArray)
                        Visit(resultArray.Elem, true, method.Signature, Frame, policy, element: true);
                    if (method.View.OwnsValueSlots(policy))
                    {
                        // The selected virtual slot owns its calling convention. A more
                        // concrete spelling of an inherited bound cannot remove its storage witness.
                        foreach (var edge in method.View.Overrides)
                            if (edge.DeclarationId.OrDefault() is string id && methods.TryGetValue(id, out var inherited))
                                foreach (var i in inherited.StorageIndices)
                                    method.Signature.Add(new TypeNode.Tv("method", i), RepresentationRole.Storage);
                        void DemandValue(TypeNode physical, TypeNode semantic)
                        {
                            if (physical is TypeNode.Tv { Scope: "method" } actual)
                                method.Signature.Add(actual, RepresentationRole.Storage);
                            if (semantic is not TypeNode.Tv { Scope: "method" } variable) return;
                            // A private, unconstrained scalar already carried in object
                            // needs no published storage proof merely to describe its
                            // Kotlin type. Actual body and forwarding uses are scanned
                            // separately, including native, array and byref positions.
                            if (physical is TypeNode.Fqn { Name: "object" }
                                && method.View.Function?.Vis.OrDefault() == "private" && method.OwnsBodyFrame
                                && method.TypeParameters[variable.I].SlotBinderOrigin?.Unconstrained == true) return;
                            method.Signature.Add(variable, RepresentationRole.Storage);
                        }
                        foreach (var parameter in method.View.ValueParameters)
                        {
                            var type = parameter.Type.OrDefault();
                            DemandValue(type, parameter.KotlinType.OrDefault());
                            // A Kotlin caller can leave a generic array in a
                            // native location and the body (or an override)
                            // can read it into a Kotlin value slot.
                            if (references != null && type is TypeNode.ByRef { Of: TypeNode.Tv variable }
                                && UnsignedArrayViewLowering.HasNativeArrayBound(variable, owner.View.Parameters.OrEmpty(),
                                    method.TypeParameters, references))
                                method.Signature.Add(variable, RepresentationRole.Storage);
                        }
                        DemandValue(method.View.Return, method.View.SourceReturn);
                    }
                    if (method.View.Function != null || method.Declaration is BirInheritedClassMethod)
                        foreach (var parameter in method.View.ValueParameters) Graph(parameter, method.Signature);
                    else foreach (var parameter in method.View.SignatureParameters) Type(parameter, method.Signature);
                    Type(method.View.Return, method.Signature, method.View.Function?._preparedDelegateReturnArgument.OrDefault() == true);
                    if (!method.View.Inherited)
                        foreach (var parameter in method.TypeParameters) Graph(parameter, method.Signature);
                    else
                    {
                        var constraints = new Variables();
                        foreach (var parameter in method.TypeParameters) Graph(parameter, constraints);
                        foreach (var role in CompanionRoles) method.Signature.For("method", role).UnionWith(constraints.For("method", role));
                    }
                    foreach (var statement in method.View.Body ?? Array.Empty<IBirStatement>()) Graph((BirGraphValue)statement, method.Body);
                }
            }
            foreach (var owner in owners.Where(owner => owner.CapturedOwner != null))
                foreach (var index in owner.Frame.NullableIndices)
                    if (index >= owner.CaptureOffset && index < owner.CaptureOffset + owner.CapturedOwner.View.Parameters.OrEmpty().Length)
                        owner.CapturedOwner.Body.Type.Add(index - owner.CaptureOffset);
            changed = Count(owners) != before;
        } while (changed);
        return owners;
    }

    internal static IReadOnlyDictionary<BirGraphValue, BirFunctionDeclaration> BindLocalFunctions(IReadOnlyList<BirFileDeclaration> roots)
    {
        var result = new Dictionary<BirGraphValue, BirFunctionDeclaration>(ReferenceEqualityComparer.Instance);
        foreach (var root in roots)
        {
            var declarations = new Dictionary<string, BirFunctionDeclaration>(StringComparer.Ordinal);
            var uses = new List<(BirGraphValue Node, string Id)>();
            void Walk(BirGraphValue node)
            {
                if (node is BirAttribute or IBirExecutablePayload) return;
                var id = node switch {
                    BirLocalFunction value => value.Id.OrDefault(), BirCallLocal value => value.Id.OrDefault(),
                    BirLocalFunctionReference value => value.Id.OrDefault(), _ => null,
                };
                if (node is BirLocalFunction or BirCallLocal or BirLocalFunctionReference)
                {
                    if (id == null) throw new InvalidOperationException("Local function edge has no lexical identity");
                    uses.Add((node, id));
                    if (node is BirLocalFunction { Decl.HasValue: true } declaration && !declarations.TryAdd(id, declaration.Decl.Value))
                        throw new InvalidOperationException("Duplicate local function identity: " + id);
                }
                node.VisitChildren(Walk);
            }
            Walk(root);
            foreach (var use in uses) result.Add(use.Node, declarations[use.Id]);
        }
        return result;
    }

    static int Count(IEnumerable<SourceOwnerDemand> owners) => owners.Sum(owner => owner.Signature.Count + owner.Body.Count
        + owner.Methods.Sum(method => method.Signature.Count + method.Body.Count));

    static void Scan(BirGraphValue node, Variables result, Func<TypeNode.Fqn, NullableRepresentationFrame> types,
        CallFrames methods, IReadOnlyDictionary<BirGraphValue, NullableRepresentationFrame> selectedFrames,
        GenericRepresentationPolicy policy = null, NullableWitnessDemand witnesses = null,
        IReadOnlyDictionary<BirGraphValue, NullableStorageInitializers.Plan> initializers = null)
    {
        if (node is IBirExecutablePayload) return;
        if (initializers?.TryGetValue(node, out var initializer) == true)
        {
            // Body demand is monotonic; field and method applications reached
            // later in the fixed point can disqualify the proposed cut.
            Scan(node, initializer.Demand, types, methods, selectedFrames, policy, witnesses);
            if (!initializer.Demand.OwnerNullableOnly) initializer.Demand.CopyTo(result);
            else foreach (var operand in initializer.Inputs.Arguments)
                Scan((BirGraphValue)operand, result, types, methods, selectedFrames, policy, witnesses);
            return;
        }
        var application = node.ApplicationTypeArguments.OrDefault();
        if (witnesses?.QualifiedReifiedArguments(node, application) is { } qualified)
            foreach (var index in qualified)
                RequireRepresentation(application[index], RepresentationRole.NonNull, result);
        if (selectedFrames.TryGetValue(node, out var selectedFrame))
        {
            var arguments = node is BirLocalFunction local ? local.Decl.Value._syntheticTypeArgs.OrDefault() : node.ApplicationTypeArguments.OrDefault();
            if (selectedFrame.RequiresMetadata)
            {
                if (arguments?.Length != selectedFrame.SourceArity) throw new InvalidOperationException("Selected callable arguments do not match their declaration frame");
                foreach (var slot in selectedFrame.Companions)
                    if (node is not BirLocalFunction || arguments[slot.SourceIndex] is TypeNode.Tv { Scope: "type" })
                        RequireRepresentation(arguments[slot.SourceIndex], slot.Representation, result);
            }
            if (node is BirLocalFunction) return;
        }
        if (node is BirGraphNode && NullableRepresentationViews.MethodFrameId(node) is string id
            && methods.Select(node, id, ref application) is { RequiresMetadata: true } frame)
        {
            var arguments = application;
            if (arguments?.Length != frame.SourceArity) throw new InvalidOperationException("Generic call does not match its declared nullable frame");
            foreach (var slot in frame.Companions) RequireRepresentation(arguments[slot.SourceIndex], slot.Representation, result);
        }
        var snapshot = NullableRepresentationViews.ReturnFacts(node);
        // A suspend function value resumes through object. Its result can need
        // a storage witness even when T occurs only inside the callback type
        // and is neither a scalar parameter nor the enclosing method's result.
        if (node is BirFunctionInvoke { InvokedType.Value: TypeNode.Fn { Suspend: true, Ret: TypeNode.Tv resumed } })
            result.Add(resumed, RepresentationRole.Storage);
        if (IndexedLocations(node) is { } addresses)
            foreach (var (_, component) in addresses) Visit(component, true, result, types, policy, element: true);
        if (UnstampedOpenElement(node) is { } inferred)
            Visit(inferred, true, result, types, policy, element: true);
        node.RewriteRepresentationInPlace((ownership, role, type) => {
            if (NullableRepresentationViews.Frozen(ownership) || role is BirRepresentationRole.Declaration
                or BirRepresentationRole.DeclaredMemberType or BirRepresentationRole.TypeParameterDeclarations or BirRepresentationRole.Foreign
                || role == BirRepresentationRole.Return && snapshot.DeclarationReturn) return type;
            var nativeRead = role is BirRepresentationRole.Return or BirRepresentationRole.ResultStamp
                && node is BirFieldGet or BirStaticFieldGet or BirLateinitGet && policy?.IsNativeField(node) == true;
            var arrayComponent = IsOpenArrayComponent(node, role, type);
            if (ReifiedArrayTarget(node, role, type, component => {
                Visit(component, true, result, types, policy, element: true);
                return component;
            }) != null) return type;
            Visit(type, role == BirRepresentationRole.TypeArguments || nativeRead
                || role == BirRepresentationRole.Element && NullableGenericErasure.IsArgumentElementKind((node as BirGraphNode)?.Tag),
                result, types, policy, element: arrayComponent);
            return type;
        }, (ownership, role, child) => {
            if (!NullableRepresentationViews.Frozen(ownership) && ownership != BirGenericFrameRole.OverrideDeclaration
                && role is not (BirRepresentationRole.Attributes or BirRepresentationRole.InheritedImplementation
                    or BirRepresentationRole.Declaration or BirRepresentationRole.TypeParameterDeclarations))
                Scan(child, result, types, methods, selectedFrames, policy, witnesses, initializers);
        });
    }

    // An indexed ref operand is a storage location. Its caller-side array
    // component is independent of the selected method's value/constraint slot.
    internal static List<(BirArrayGet, TypeNode)> IndexedLocations(BirGraphValue node)
    {
        (IBirExpression[] args, TypeNode[] sig) = node switch {
            BirCallStatic s => (s.Args.OrDefault(), s.Sig.OrDefault()),
            BirCallInstance c => (c.Args.OrDefault(), c.Sig.OrDefault()),
            BirConstrainedCall c => (c.Args.OrDefault(), c.Sig.OrDefault()),
            _ => (null, null),
        };
        if (args == null || sig == null || args.Length != sig.Length) return null;
        List<(BirArrayGet, TypeNode)> result = null;
        for (int i = 0; i < args.Length; i++)
            if ((args[i] is BirByRefOf address ? address.Inner.OrDefault() : args[i]) is BirArrayGet read &&
                SignatureValueTypes.Of(sig[i]) is TypeNode.ByRef &&
                (read.Elem.OrDefault() ?? ArrayConstructionLowering.ArrayElementOf(BirGraphStaticType.Surface(read.Array.OrDefault(),
                    System.Collections.Immutable.ImmutableDictionary<BirLocalBinding, TypeNode>.Empty))) is { } component)
                (result ??= new()).Add((read, component));
        return result;
    }

    internal static bool IsOpenArrayComponent(BirGraphValue node, BirRepresentationRole role, TypeNode type) =>
        role == BirRepresentationRole.Element
        && node is BirNewArray or BirNewArraySized or BirNewArrayInit or BirArraySet or BirSpreadConcat
        && (type is TypeNode.Tv or TypeNode.Nullable { Of: TypeNode.Tv });

    // A reified Array<T> operation checks the component that array allocation
    // would select, not the CLR type argument used to call an ordinary method.
    // Unchecked non-reified casts still use their representative Kotlin bound.
    internal static TypeNode ReifiedArrayTarget(BirGraphValue node, BirRepresentationRole role, TypeNode type,
        Func<TypeNode, TypeNode> component)
    {
        if (role != BirRepresentationRole.ValueType || !(node switch {
            BirIsInstance => true, BirCast cast => cast.ReifiedTypeOperand.OrDefault(),
            BirInstanceOrNull test => test.ReifiedTypeOperand.OrDefault(), _ => false,
        })) return null;
        return OpenArrayComponents(type, component);
    }

    internal static TypeNode OpenArrayComponents(TypeNode target, Func<TypeNode, TypeNode> component) =>
        target switch {
            TypeNode.Array a when KotlinTypeWitness.Variable(a.Elem) != null => a with { Elem = component(a.Elem) },
            TypeNode.Array a when OpenArrayComponents(a.Elem, component) is { } inner => a with { Elem = inner },
            TypeNode.Nullable n when OpenArrayComponents(n.Of, component) is { } inner => n with { Of = inner },
            TypeNode.Oblivious o when OpenArrayComponents(o.Of, component) is { } inner => o with { Of = inner },
            _ => null,
        };

    internal static TypeNode UnstampedOpenElement(BirGraphValue node)
    {
        var receiver = node is BirArraySet set && !set.Elem.HasValue ? set.Array.OrDefault() : null;
        if (receiver == null) return null;
        var element = ArrayConstructionLowering.ArrayElementOf(BirGraphStaticType.Surface(receiver,
            System.Collections.Immutable.ImmutableDictionary<BirLocalBinding, TypeNode>.Empty));
        return IsOpenArrayComponent(node, BirRepresentationRole.Element, element) ? element : null;
    }
}
