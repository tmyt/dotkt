using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using DeclarationBinding = CurrentDeclarationBindings.DeclarationBinding;

static partial class FBoundStarProjectionErasure
{
    sealed record SourceBodyScope
    {
        internal IReadOnlyList<BirTypeParameter> TypeParameters { get; init; }
        internal IReadOnlyList<BirTypeParameter> MethodParameters { get; init; }
        internal IReadOnlySet<int> ExistentialTypes { get; init; }
        internal IReadOnlySet<int> ExistentialMethods { get; init; }
        internal TypeNode.Fqn ThisType { get; init; }
        internal TypeNode.Fqn BaseType { get; init; }
        internal GenericArrayStorageLowering.SourceTypeOperationFrame OwnerFrame { get; init; }
        internal GenericArrayStorageLowering.SourceTypeOperationFrame MethodFrame { get; init; }
        internal bool Bound { get; init; }
        internal bool ArrayShape { get; init; }
        internal bool Descriptor { get; init; }
        internal DeclarationBinding ParameterOwner { get; init; }
        internal int ParameterIndex { get; init; } = -1;
        internal bool RepresentationCompanion { get; init; }
    }

    internal static void RewriteCarrierBodiesSource(IReadOnlyList<BirFileDeclaration> roots,
        CarrierRealizationContext context, IReadOnlyList<SharedSyntheticSynthesis.CellStorage> cells,
        Func<TypeNode, IBirExpression, IBirExpression> componentPredicate)
    {
        var state = new SourceRewriteState(context, componentPredicate);
        foreach (var root in roots)
        {
            RewriteSource(new BirGraphSlot(() => root, replacement => {
                if (!ReferenceEquals(replacement, root)) throw new InvalidOperationException("Carrier rewriting replaced a file declaration");
            }), new(), state, typesOnly: false);
        }
        NormalizeSourceFixedPoint(roots, state, cells);
        state.ClearProjectionFacts();
    }

    internal static void ProjectMaterializedTypesSource(IReadOnlyList<BirClassDefinition> types,
        CarrierRealizationContext context)
        => ProjectMaterializedTypesSource(types, new SourceRewriteState(context, (_, _) => null));

    internal static void ProjectMaterializedTypesSource(IReadOnlyList<BirClassDefinition> types,
        CarrierRealizationContext context, CurrentPhysicalTypeView current, CarrierProjectionContext projection)
        => ProjectMaterializedTypesSource(types, new SourceRewriteState(context, (_, _) => null, current, projection));

    static void ProjectMaterializedTypesSource(IReadOnlyList<BirClassDefinition> types, SourceRewriteState state)
    {
        foreach (var type in types)
            RewriteSource(new BirGraphSlot(() => type, replacement => {
                if (!ReferenceEquals(replacement, type)) throw new InvalidOperationException("Late carrier projection replaced a type declaration");
            }), new(), state, typesOnly: true);
    }

    static SourceBodyScope SourceChildScope(BirGraphValue node, SourceBodyScope scope, SourceRewriteState state,
        bool typesOnly)
    {
        BirTypeParameter[] Parameters(OptionalField<BirTypeParameter[]> vector)
            => vector.HasValue ? vector.Value.Select(value => (BirTypeParameter)value.DeepClone()).ToArray() : null;
        if (node is IBirTypeDeclaration type && IsTypeDefinition(type.Kind.OrDefault()))
        {
            var parameters = Parameters(type.TypeParams);
            if (!typesOnly) ProjectDependentTypeConstraintsSource(type, state.Projection);
            var facts = NullableRepresentationViews.TypeFacts(node);
            return scope with { TypeParameters = parameters, MethodParameters = null,
                BaseType = type.Base.OrDefault() as TypeNode.Fqn,
                ExistentialTypes = SourceExistentialParameters(parameters, "type"), ExistentialMethods = null,
                ThisType = type.Name.HasValue ? new TypeNode.Fqn(type.Name.Value,
                    Enumerable.Range(0, type.TypeParams.OrEmpty().Length).Select(index => (TypeNode)new TypeNode.Tv("type", index)).ToArray()) : scope.ThisType,
                OwnerFrame = new(parameters, facts?.NullableFrame, facts?.Bounds), MethodFrame = null };
        }
        if (!SourceCallableBody(node).HasValue || !SourceCallableHasParameters(node)) return scope;
        var methodParameters = node switch {
            BirFunctionDeclaration value => Parameters(value.TypeParams), BirNewSuspendLambda value => Parameters(value.TypeParams),
            BirClosureDefinition value => Parameters(value.TypeParams), _ => null,
        };
        // `newSuspendLambda` and inline construction bodies carry parameter
        // snapshots but are not k-less lexical method-frame declarations in the
        // original array-cast reader. Keep that distinction explicit.
        GenericArrayStorageLowering.SourceTypeOperationFrame frame = node switch {
            BirFunctionDeclaration value => new GenericArrayStorageLowering.SourceTypeOperationFrame(methodParameters,
                value.NullableRepresentationFrame.OrDefault(), value.MethodTypeParameterBoundsPre.OrDefault()?.Bounds),
            BirConstructor => new(methodParameters, null, null),
            BirClosureDefinition value => new(methodParameters, null, value.MethodTypeParameterBoundsPre.OrDefault()?.Bounds),
            _ => new(methodParameters, scope.MethodFrame?.Frame, scope.MethodFrame?.SourceBounds),
        };
        return scope with { MethodParameters = methodParameters,
            ExistentialMethods = SourceExistentialParameters(methodParameters, "method"), MethodFrame = frame };
    }

    static IReadOnlySet<int> SourceExistentialParameters(IReadOnlyList<BirTypeParameter> parameters, string scope)
    {
        if (parameters == null || parameters.Count == 0) return null;
        var result = new HashSet<int>();
        var changed = true;
        while (changed)
        {
            changed = false;
            for (var index = 0; index < parameters.Count; index++)
                if (!result.Contains(index) && parameters[index].Constraints.OrEmpty().Any(bound => ContainsExistential(bound,
                    scope == "type" ? result : null, scope == "method" ? result : null))) changed |= result.Add(index);
        }
        return result.Count == 0 ? null : result;
    }

    static void RewriteSource(BirGraphSlot slot, SourceBodyScope scope, SourceRewriteState state, bool typesOnly)
    {
        var node = slot.Value;
        if (node is null or IBirExecutablePayload or BirMethodWitness) return;
        var projectedRead = node is BirArrayGet read && state.ProjectedRead(read);
        TypeNode.Fqn writableSemantic = null, writablePhysical = null;
        var writable = false;
        if (!typesOnly)
        {
            PreserveClosedNativeConstructionViews(node, state);
            var sourceType = SourceCarrierExpressionType(node);
            if (node is IBirExpression && !node.NativeArrayBoundValue &&
                (node.ErasedValueVariableFact.OrDefault() ?? sourceType) is TypeNode.Tv arrayVariable)
                node.NativeArrayBoundValue = UnsignedArrayViewLowering.HasNativeArrayBound(arrayVariable,
                    scope.TypeParameters, scope.MethodParameters, state.References);
            if (sourceType is TypeNode.Array expression
                && TryWritableVariantArrayElement(expression.Elem, state.Projection, out var semantic, out _))
                state.ArrayProjection(node, semantic);
            var array = SourceArrayReceiver(node);
            if (SourceCarrierExpressionType(array as BirGraphValue) is TypeNode.Array receiver
                && TryWritableVariantArrayElement(receiver.Elem, state.Projection, out var receiverSemantic, out _))
                state.ArrayProjection((BirGraphValue)array, receiverSemantic);
            if (SourceArrayElement(node) is { } element)
                writable = TryWritableVariantArrayElement(element, state.Projection, out writableSemantic, out writablePhysical);
        }
        var childScope = SourceChildScope(node, scope, state, typesOnly);
        if (!typesOnly)
        {
            node = LowerProjectedConstructionSource(node, state, scope.ExistentialTypes, scope.ExistentialMethods);
            node = BindStarFieldThroughCanonicalGetterSource(node, state);
            node = BindProjectedFieldStorageSource(node, state, scope);
            BindProjectedConstraintMemberSource(node, scope.TypeParameters, scope.MethodParameters, state);
            if (node is BirCallInstance { OwnerType.HasValue: true, DeclarationId.HasValue: true, TypeArgs.HasValue: true } use &&
                use.OwnerType.Value is TypeNode.Fqn { Args.Length: > 0 } receiverOwner && use.SelectedOwnerUppers == null)
            {
                var id = use.DeclarationId.Value;
                var local = receiverOwner.DeclarationAssembly != null ? null
                    : state.Demand.Preparation.Bindings.SourceLocalDeclarations.GetValueOrDefault((receiverOwner.Name, id));
                var mapping = local?.Source is BirFunctionDeclaration sourceMethod ? sourceMethod.OwnerDependentSourceSlots
                    : state.References.SelectedOwnerUpperSlots(id, receiverOwner.Name);
                if (mapping?.Any(p => p.Value.Length != 0) == true)
                {
                    var layout = local == null ? state.Projection.ClassApplicationLayout(receiverOwner) : null;
                    use.SelectedOwnerUppers = mapping.Where(p => p.Value.Length != 0).ToDictionary(p => p.Key, p => p.Value
                        .Select(o => receiverOwner.Args[layout?.SourcePosition(o) ?? o]).Select(t => state.Projection.Rewrite(t)).ToArray());
                }
            }
            var exactDispatch = PrepareConstructedDispatch(node, state);
            node = BindInheritedStarMemberSource(node, state);
            if (exactDispatch != null) node = exactDispatch(node);
            if (!projectedRead) node = BindProjectedArrayReadSource(node, state);
            node = BindProjectedArrayGenericCallSource(node, state);
            RewriteSourceVariantArrays(node, writable, writableSemantic, writablePhysical, state);
            slot.Replace(node);
        }
        var (runtimeType, runtimeOperand, exact) = SourceRuntimeOperation(node);
        var arrayCastTarget = !typesOnly && !exact && node is (BirCast or BirIsInstance or BirInstanceOrNull) ? runtimeType : null;
        var earlyOperand = !typesOnly && node is (BirCast or BirInstanceOrNull) && runtimeOperand != null;
        if (earlyOperand)
            // The early operand walk enters the ordinary array-shape frame,
            // while retaining the enclosing declaration/bound scope.
            RewriteSource(SourceRuntimeOperandSlot(node), childScope with { ArrayShape = false }, state, typesOnly: false);
        if (!typesOnly) RewriteSourceRuntimeClassifier(node, scope.ThisType, state);
        var positions = new Dictionary<string, int>(StringComparer.Ordinal);
        node.RewriteOwnFieldsInPlace((field, _, type) => {
            // A final MethodImpl describes a closed declaration, not independently erasable values.
            if (node is BirMethodImpl descriptor && state.SelectedSlotOwners?.Contains(descriptor) == true
                && field is "owner" or "params" or "ret")
                return type;
            var index = positions.GetValueOrDefault(field);
            positions[field] = index + 1;
            var facts = SourceTypeSlotFacts(node, state.Projection, scope.Descriptor, state.LocalClrAliases, state.SharedOuters);
            var bound = scope.Bound || BoundTypeSlot(facts, field) || field == "type" && (node is BirIsInstance { ExactDispatchOwner: true }
                || node is BirCast && exact && runtimeOperand is BirGraphValue operand && SourceExactOuter(operand));
            var shape = scope.ArrayShape || NativeArrayTypeSlot(facts, field);
            // An inner still captures its actual enclosing instance. Where
            // that declaration has two implementations, store the common
            // Kotlin carrier rather than asserting one exact CLR TypeDef.
            var sharedOuter = type is TypeNode.Fqn o && IsLocalSharedOuter(o, state);
            if (field == "typeArgs") return RewriteSourceMethodArgument(node, type, index, state, bound, shape);
            if (field is "argTypes" or "memberSignature" && SourceArguments(node) is { } arguments)
                return state.Projection.Rewrite(type, bound,
                    preserveConstructedHead: !sharedOuter && (field == "argTypes" && index < arguments.Length && SourceExactOuter((BirGraphValue)arguments[index])
                        || IsSourceInnerOuterSlot(node, index, state)), preserveArrayShape: shape);
            if (field == "delegationSig" && node is BirConstructor constructor)
            {
                var nativeBase = !constructor.ThisArgs.HasValue && constructor.BaseArgs.HasValue
                    && scope.BaseType != null && state.Projection.UsesNativeOwner(scope.BaseType, state.LocalClrAliases);
                return state.Projection.Rewrite(type, bound,
                    preserveConstructedHead: !sharedOuter && constructor.DelegationOuterSlot.HasValue && constructor.DelegationOuterSlot.Value == index
                        || nativeBase && IsExactNativeArrayWitness(type, state.Projection),
                    preserveArrayShape: nativeBase);
            }
            // Preserve a concrete row's physical shape. An open Kotlin row
            // instead stores any compatible CLR array, including value arrays.
            if (field == "elem" && node is BirNewArray or BirNewArrayInit or BirNewArraySized or BirSpreadConcat && type is TypeNode.Array)
            {
                TypeNode Row(TypeNode t) => t is TypeNode.Array a ? new TypeNode.Array(Row(a.Elem), a.Rank, a.SzArray)
                    : state.Projection.Rewrite(t, bound, preserveConstructedHead: true, preserveArrayShape: true);
                return Row(NullableRepresentationTypes.FinalizeElementStorage(type, () => state.References.ArrayStorageType));
            }
            // The inherited row is lowered from its selected declaration after value
            // projection. Erasing it here loses the source occurrence that owns that row.
            if (!typesOnly && field == "constraints" && scope.ParameterOwner?.Source is BirFunctionDeclaration method
                && method._ownerConstraintOverrideBounds.OrDefault()?.Rows.Any(row =>
                    row.Index == scope.ParameterIndex && row.Bound.Equals(type)) == true) return type;
            if (field == "constraints" && scope.ParameterOwner != null
                && state.Demand.NativeProofs.IsPhysicalConstraint(scope.ParameterOwner, scope.ParameterIndex, type)) bound = true;
            // A selected event on an existential receiver dispatches on its
            // carrier. Its declaring MethodDef remains on the original head.
            // Close the dispatch source before stars become ordinary object arguments.
            if (field == "type"
                && node is (BirEventAdd { NativeDeclaringOwner.HasValue: true } or BirEventRemove { NativeDeclaringOwner.HasValue: true })
                && type is TypeNode.Fqn { Args: { } eventArguments } eventOwner && eventArguments.Any(IsExistentialArgument)
                && state.References.TryReferenceExistentialCarrier(eventOwner, out var carrier))
                return carrier;
            var projectedType = state.Projection.Rewrite(type, bound, preserveConstructedHead:
                ConstructionHeadSlot(facts, field)
                || node is BirMemberReference && field == "declaringType"
                || (ArrayComponentTypeSlot(facts, field) || NativeLocationTypeSlot(facts, field)) && PreservesNativeWitnessHead(type, state.Projection)
                || ExactReceiverTypeSlot(facts, field) && !(facts.ExactOuter && sharedOuter && field != "ownerType")
                || facts.TypeDefinition && field is "base" or "interfaces"
                || node is BirFunctionDeclaration && field == "pendingOverrideOwner"
                || node is BirEventAdd or BirEventRemove && field == "nativeDeclaringOwner"
                || facts.DeclarationDescriptor && field == "owner", preserveArrayShape: shape,
                sourceOverrideOwner: node is BirOverride or BirInheritedOverrideTarget);
            if (type is TypeNode.Fqn source && projectedType is TypeNode.Fqn projected && source != projected)
            {
                if (node is IBirTypeDeclaration declaration && (field is "base" or "interfaces"))
                    state.SupertypeProjections.Record(declaration.Name.Value, source, projected);
                else if (node is BirOverride or BirInheritedOverrideTarget && field == "owner")
                    node.SourceOverrideApplication ??= source;
            }
            return node is BirTypeParameter row && field == "constraints" && !scope.RepresentationCompanion
                ? state.Projection.PreserveReferenceBound(row, type, projectedType) : projectedType;
        }, (field, role, child) => {
            // A use-site override edge selects a source declaration, not an
            // application of its physical frame. The expression's owner is
            // rewritten separately above.
            if (role == BirGenericFrameRole.OverrideDeclaration && node is IBirExpression) return;
            if (!typesOnly && earlyOperand && field == "e") return;
            var facts = SourceTypeSlotFacts(node, state.Projection, scope.Descriptor, state.LocalClrAliases);
            var next = childScope with { Bound = scope.Bound || BoundTypeSlot(facts, field),
                ArrayShape = scope.ArrayShape || NativeArrayTypeSlot(facts, field),
                Descriptor = role == BirGenericFrameRole.OverrideDeclaration
                    || field is "clrBaseImpls" or "clrInterfaceImpls" or "inheritedImplementation",
                ParameterOwner = null, ParameterIndex = -1, RepresentationCompanion = false };
            if (field == "typeParams" && child.Value is BirTypeParameter)
            {
                var index = positions.GetValueOrDefault(field);
                positions[field] = index + 1;
                var frame = node is BirFunctionDeclaration fn ? fn.NullableRepresentationFrame.OrDefault()
                    : NullableRepresentationViews.TypeFacts(node)?.NullableFrame;
                next = next with { RepresentationCompanion = IsRepresentationCompanion(frame, index) };
                if (state.Demand.Preparation.Bindings.TryGetCapturedSource(node, out var binding))
                    next = next with { ParameterOwner = binding, ParameterIndex = index };
            }
            RewriteSource(child, next, state, typesOnly);
        });
        if (typesOnly) return;
        node = BindProjectedArrayReadSource(node, state);
        node = BindProjectedArrayGenericCallSource(node, state);
        if (arrayCastTarget != null)
            node = GenericArrayStorageLowering.LowerTypeOperation(node, arrayCastTarget,
                childScope.OwnerFrame, childScope.MethodFrame, state.References,
                type => type is TypeNode.Fqn { Args: { Length: > 0 } } application
                    && state.Projection.TryExistentialCarrier(application, out var carrier)
                    ? carrier : state.Projection.Rewrite(type),
                // Erasure selects a Kotlin upper bound before projection. An interface
                // need not have a corresponding TypeDef in the shipped image.
                type => StripSourceNullability(type) is TypeNode.Fqn named && (named.DeclarationAssembly == null
                    && state.Definition(named.Name) is { } definition
                        ? definition.Kind.OrDefault() == "interface" : state.References.IsInterfaceType(named)),
                state.Projection.RequiresOpaqueVariantAlias, state.ComponentPredicate);
        node = TypedGenericArrayStorageLowering.LowerOperation(node, state.References);
        if (node is BirNewArray or BirNewArrayInit or BirNewArraySized or BirSpreadConcat &&
            SourceArrayElement(node) is TypeNode.Tv variable &&
            (variable.Scope == "method" ? childScope.MethodFrame : childScope.OwnerFrame)?.Frame is { } frame &&
            variable.I < frame.PhysicalArity && frame.PhysicalSlot(variable.I) is { } componentSlot &&
            NullableRepresentationFrame.IsElement(componentSlot.Representation))
        {
            // An open factory must allocate for the caller's actual component,
            // but read/write values with the Kotlin element representation.
            // Keep both as owning graph operands across inline/closure lowering.
            var ordinary = new TypeNode.Tv(variable.Scope, frame.SourcePosition(componentSlot.SourceIndex));
            node = new BirValueBlock { FreshArrayWitness = true, Type = new TypeNode.Array(variable),
                Stmts = new IBirStatement[] { new BirExpressionStatement { Expr = new BirClassReference { Type = ordinary } } },
                Result = OptionalField<IBirExpression>.Of((IBirExpression)node) };
        }
        if (node is BirNewArray or BirNewArrayInit or BirNewArraySized or BirSpreadConcat
            && state.ArrayProjection(node) is TypeNode.Fqn { Args.Length: > 0 } component
            && !ContainsExistentialProjection(component) && state.Projection.TryExistentialCarrier(component, out var elementCarrier))
        {
            // Preserve the allocation's component, not a future caller's requested
            // type. Its Kotlin value view stays carrier[] even across assemblies.
            SetSourceArrayElement(node, state.Projection.Rewrite(component, preserveConstructedHead: true, preserveArrayShape: true));
            node = new BirValueBlock { Type = new TypeNode.Array(elementCarrier),
                Stmts = Array.Empty<IBirStatement>(), Result = OptionalField<IBirExpression>.Of((IBirExpression)node) };
            state.ArrayProjection(node, component);
        }
        node = BindProjectedFieldStorageSource(node, state);
        node = BindInheritedStarMemberSource(node, state);
        if (node is BirCallInstance call && call.OwnerType.OrDefault() is TypeNode.Fqn erased
            && (state.Owners.Values.Any(owner => owner.ErasedName == erased.Name) || state.References.IsExistentialPhysicalOwner(erased)))
            call.Virtual = true;
        slot.Replace(node);
        if (SourceCallableBody(node).HasValue && SourceCallableHasParameters(node)) NormalizeInnerFactoryLocalsSource(node, state);
    }

    // A named native type can become object in ordinary Kotlin value storage.
    // Project its selected declaration application while the method's exact
    // source arguments still distinguish e.g. a constructed class and a
    // variant carrier. Use the same selection as a CLR construction.
    static void PreserveClosedNativeConstructionViews(BirGraphValue node, SourceRewriteState state)
    {
        if (node is not (BirCallStatic or BirCallInstance or BirConstrainedCall or BirNewDelegate or BirNewBoundDelegate) ||
            node.ClosedNativeConstructionViews != null || node.DeclarationIdentityFact.OrDefault() is not string id ||
            node.ApplicationTypeArguments.OrDefault() is not { Length: > 0 } arguments) return;
        var owner = SourceSelectedOwner(node) as TypeNode.Fqn;
        var binding = owner?.DeclarationAssembly == null ? state.Demand.NativeProofs.LocalSourceMethodBinding(id) : null;
        var declaration = binding?.Source as BirFunctionDeclaration;
        var signature = declaration == null ? state.References.PhysicalDeclarationSignature(id) : default;
        var types = declaration != null ? ProjectedMethodPlan.MaterialSignature(declaration.Params.OrEmpty(), declaration.Ret.OrDefault())
            : (signature.Parameters ?? []).Append(signature.Return).Where(t => t != null);
        var related = false;
        List<TypeNode.Fqn> uses = null;
        foreach (var type in types)
            BirGraphNameFields.VisitTypeNodes(type, t => {
                if (t is not TypeNode.Fqn { Args.Length: > 1 } application ||
                    !application.Args.All(a => a is TypeNode.Tv { Scope: "method" } v && (uint)v.I < (uint)arguments.Length) ||
                    SelectedDependentNativeFormals(application, state.References, requireDistinct: false) is not { } rows) return;
                related |= RelatedNativeBinders(application, rows).Count != 0;
                if (uses?.Contains(application) != true) (uses ??= []).Add(application);
            });
        if (!related || uses == null) return;
        var selected = new List<ProjectedMethodPlan.RelatedUse>();
        foreach (var use in uses)
        {
            var closed = SubstituteDeclarationTypeArguments(use, owner?.Args ?? [], arguments);
            bool open = false;
            BirGraphNameFields.VisitTypeNodes(closed, n => open |= n is TypeNode.Tv);
            if (!open && state.Projection.Rewrite(closed, preserveConstructedHead: true) is TypeNode.Fqn physical)
                selected.Add(new(use, physical));
        }
        if (selected.Count != 0) node.ClosedNativeConstructionViews = selected.ToArray();
    }

    static TypeNode RewriteSourceMethodArgument(BirGraphValue call, TypeNode argument, int index,
        SourceRewriteState state, bool bound, bool preserveArray, HashSet<int> closing = null)
    {
        if (state.MethodWitnesses.TryGetValue(call, out var byIndex) && byIndex.TryGetValue(index, out var established) && established == argument)
            return established;
        var selection = state.SelectedMethodArgumentSlots.GetValueOrDefault(call);
        var identity = selection.Slot ?? call.DeclarationIdentityFact.OrDefault();
        var owner = SourceSelectedOwner(call) as TypeNode.Fqn;
        var selected = owner != null && identity != null
            && state.Demand.Preparation.Bindings.SourceLocalDeclarations.TryGetValue((owner.Name, identity), out var declaration)
            ? declaration : state.Demand.NativeProofs.LocalSourceMethodBinding(identity);
        var source = selection.Source == null ? selected : state.Demand.NativeProofs.LocalSourceMethodBinding(selection.Source);
        var sourceId = selection.Source ?? identity;
        var frame = source != null ? (source.Source as BirFunctionDeclaration)?.NullableRepresentationFrame.OrDefault()
            : state.References.NullableMethodFrame(sourceId);
        if (frame != null && frame.PhysicalArity != call.ApplicationTypeArguments.Value.Length)
            throw new InvalidOperationException("Selected method arguments disagree with the declaration's representation frame");
        var role = frame?.PhysicalSlot(index).Representation;
        var elementWitness = NullableRepresentationFrame.IsElement(role);
        BirTypeParameter[] NativeParameters() => call switch {
            BirGenericInstance c => ClrMemberResolution.SelectedMethodTypeParametersInPhysicalFrame(c, state.References),
            BirGenericStatic c => ClrMemberResolution.SelectedMethodTypeParametersInPhysicalFrame(c, state.References),
            BirCallInstance c when identity == null && c.MemberSignature.HasValue => c.MemberMethodTypeParams.OrDefault(),
            BirCallStatic c when identity == null && c.MemberSignature.HasValue => c.MemberMethodTypeParams.OrDefault(),
            _ => null,
        };
        // The nominal Kotlin value cannot satisfy a native array class
        // constraint. Use the selected declaration's array storage witness.
        if (state.References.UnsignedView(argument) is { } unsigned)
        {
            var selectedApplication = state.Projection.SelectPhysicalMethodApplication(selected?.Source as BirFunctionDeclaration,
                identity, frame, owner, call.ApplicationTypeArguments.Value, NativeParameters());
            if (state.Projection.UnsignedArrayWitness(selectedApplication, index, unsigned) is { } vector)
                return vector;
        }
        // Inlining can introduce a projection after the element argument
        // was selected. Finish that argument before treating it as a CLR shape.
        if (elementWitness)
            argument = NullableRepresentationTypes.FinalizeElementStorage(argument, () => state.References.ArrayStorageType);
        var witness = frame == null || role
            is NullableRepresentationFrame.Role.Ordinary or NullableRepresentationFrame.Role.Nullable or NullableRepresentationFrame.Role.NonNull;
        var factory = call switch { BirCallInstance value => value._innerFactoryArguments.OrDefault(),
            BirCallStatic value => value._innerFactoryArguments.OrDefault(), _ => false };
        // Nothing has no runtime instances. Its ordinary object representation
        // is not a valid method witness for a constrained existential slot.
        if (selection.Slot != null && NodeType.IsNothing(argument))
        {
            var entry = state.Projection.SelectPhysicalMethodApplication(selected?.Source as BirFunctionDeclaration,
                identity, frame, owner, call.ApplicationTypeArguments.Value);
            var applicationSlot = entry.Slot(index);
            // A constrained storage row carries the interface proofs of its
            // ordinary row. Use the same bottom witness for this pair only;
            // unconstrained companions keep their own representation.
            if (role is NullableRepresentationFrame.Role.Storage or NullableRepresentationFrame.Role.NullableStorage
                && applicationSlot.Formal?.Constraints.OrEmpty().Length > 0)
                applicationSlot = entry.Slot(frame.SourcePosition(frame.PhysicalSlot(index).SourceIndex));
            if ((witness || applicationSlot.Index != index)
                && applicationSlot.Formal?.Constraints.OrEmpty() is [TypeNode.Fqn { Args: null or [] } constraint]
                && (state.Owners.Values.Any(row => row.ErasedName == constraint.Name)
                    || state.References.IsExistentialPhysicalOwner(constraint)))
                return constraint;
        }
        var nestedNative = witness && PreservesNestedNativeWitnessHead(argument, state.Projection);
        var exactArray = witness && StripSourceNullability(argument) is TypeNode.Array
            && !ContainsExistentialProjection(argument);
        var materialPrimary = nestedNative
            && (sourceId != null ? NeedsMaterialPrimary(index) : ClrMemberResolution.HasInvariantGenericUse(call, index, state.References));
        var arrayDemand = !exactArray ? ArrayWitnessDemand.Value : sourceId != null
            ? SelectedArrayWitnessDemand(selected, identity, index, state)
            : ClrMemberResolution.HasInvariantGenericUse(call, index, state.References)
                ? ArrayWitnessDemand.Exact : ArrayWitnessDemand.Value;
        var arrayShape = preserveArray || arrayDemand != ArrayWitnessDemand.Value;
        var projected = state.Projection.Rewrite(argument, bound, preserveArrayShape: arrayShape || elementWitness,
            preserveConstructedHead: materialPrimary
                || witness && !ContainsExistentialProjection(argument)
                && (PreservesNativeWitnessHead(argument, state.Projection)
                    || (preserveArray || arrayDemand == ArrayWitnessDemand.Exact)
                        && IsExactNativeArrayWitness(argument, state.Projection) || factory
                    || state.Demand.NativeProofs.ExactMethodArgument(source, sourceId, index)
                    || StripSourceNullability(argument) is TypeNode.Fqn alias && state.Projection.RequiresOpaqueVariantAlias(alias)
                        && !ContainsExistentialProjection(alias) && !state.Projection.ProjectionCanChangeConstruction(alias)));
        if (!witness || StripSourceNullability(argument) is not TypeNode.Fqn { Args.Length: > 0 } application
            || !state.Projection.TryExistentialCarrier(application, out var carrier)
            || StripSourceNullability(projected) != carrier) return projected;
        closing ??= new();
        if (!closing.Add(index)) return projected;
        var arguments = call.ApplicationTypeArguments.Value;
        var methodApplication = state.Projection.SelectPhysicalMethodApplication(selected?.Source as BirFunctionDeclaration,
            identity, frame, owner, arguments, NativeParameters());
        var slot = methodApplication.Slot(index);
        var proof = state.Projection.MethodClassWitness(slot,
            i => RewriteSourceMethodArgument(call, arguments[i], i, state, bound, preserveArray, closing),
            NeedsMaterialPrimary);
        closing.Remove(index);
        // An unconstrained primary used in an invariant CLR signature cannot
        // be widened to a common ancestor: List<Carrier> is not List<object>.
        // The selected declaration supplies that signature, including across DLLs.
        bool NeedsMaterialPrimary(int position)
        {
            bool Uses(TypeNode t, int direction, bool nested = false, bool sourceFrame = false)
            {
                var core = StripSourceNullability(t);
                if (core is TypeNode.Tv { Scope: "method" } v)
                {
                    var slot = !sourceFrame || frame == null ? v.I :
                        t is TypeNode.Nullable && frame.NullableIndices.Contains(v.I) ? frame.NullableVariable(v).I : frame.SourcePosition(v.I);
                    return nested && direction <= 0 && slot == position;
                }
                // An array has its own element representation, but does not erase
                // the invariant CLR container inside that element.
                if (core is TypeNode.Array array) return Uses(array.Elem, direction, nested, sourceFrame);
                if (core is not TypeNode.Fqn { Args.Length: > 0 } head) return false;
                var native = state.Projection.UsesNativeOwner(head, state.LocalClrAliases);
                for (int i = 0; i < head.Args.Length; i++)
                {
                    var sign = native ? state.References.PhysicalOwnerTypeParameterVariance(head, head.Args.Length, i) switch {
                        "out" => direction, "in" => -direction, _ => 0
                    } : nested ? 0 : direction;
                    if (Uses(head.Args[i], sign, nested || native, sourceFrame)) return true;
                }
                return false;
            }
            bool Slot(TypeNode physical, TypeNode logical, int direction) =>
                Uses(physical, direction) || state.References.IsArrayStorageType(StripSourceNullability(physical))
                    && StripSourceNullability(logical) is TypeNode.Array a && Uses(a, direction, sourceFrame: true);
            if (selected?.Source is BirFunctionDeclaration local)
                return local.Params.OrEmpty().Any(p => Slot(p.Type.OrDefault(), p.KotlinType.OrDefault(), 1))
                    || Slot(local.Ret.OrDefault(), local.RetKotlinType.OrDefault(), -1);
            var signature = state.References.PhysicalDeclarationSignature(identity);
            var logical = state.References.KotlinValueSignature(identity);
            return signature.Parameters?.Where((t, i) => Slot(t, logical.Parameters?.ElementAtOrDefault(i), 1)).Any() == true
                || Slot(signature.Return, logical.Return, -1);
        }
        // Keep the split proof alongside the Kotlin argument. Projected
        // entries consume both parts separately; fixed CLR calls must close
        // their single slot at the invocation without changing the declaration.
        if (proof?.Required.Length > 0)
        {
            if (CapturedGenericInvocation.Invocation.Admits(call) ||
                call is BirNewDelegate or BirNewBoundDelegate or BirConstrainedCall &&
                !ProjectedCallableEntries.HasFixedAbi(selected?.Source as BirFunctionDeclaration, identity, state.References))
                call.MethodWitnessFacts = call.MethodWitnessFacts.OrEmpty().Where(w => w.Argument.Value != index)
                    .Append(new BirMethodWitness { Argument = index, Primary = proof.Class,
                        Interfaces = proof.Interfaces.Cast<TypeNode>().ToArray() }).ToArray();
            return projected;
        }
        var result = proof?.Class ?? projected;
        if (result != projected && identity != null && call is (BirCallStatic or BirCallInstance or
            BirNewDelegate or BirNewBoundDelegate or BirConstrainedCall))
        {
            var material = call.MaterialMethodArguments?.ToDictionary() ?? [];
            material[index] = projected;
            call.MaterialMethodArguments = material;
        }
        if (result != projected && result is TypeNode.Fqn { Args.Length: > 0 })
        {
            if (byIndex == null) state.MethodWitnesses[call] = byIndex = new();
            byIndex[index] = result;
        }
        return result;
    }

    enum ArrayWitnessDemand { Value, Shape, Exact }

    static ArrayWitnessDemand SelectedArrayWitnessDemand(DeclarationBinding selected, string identity, int position,
        SourceRewriteState state)
    {
        var projection = state.Projection;
        var refs = state.References;
        var demand = ArrayWitnessDemand.Value;

        // Only an occurrence in the physical declaration can demand a
        // MethodSpec shape. In particular, do not walk the erased element of
        // a System.Array slot. The logical signature can identify the alias
        // policy of a surviving CLR head, but cannot add an occurrence.
        void Visit(TypeNode physical, TypeNode logical, int direction, ArrayWitnessDemand layout = ArrayWitnessDemand.Value)
        {
            if (demand == ArrayWitnessDemand.Exact) return;
            var semantic = StripSourceNullability(logical);
            switch (StripSourceNullability(physical))
            {
                case TypeNode.Tv { Scope: "method" } variable when variable.I == position && direction <= 0:
                    if (layout > demand) demand = layout;
                    break;
                case TypeNode.ByRef reference:
                    Visit(reference.Of, (semantic as TypeNode.ByRef)?.Of, 0, layout);
                    break;
                case TypeNode.Ptr pointer:
                    Visit(pointer.Of, (semantic as TypeNode.Ptr)?.Of, 0, layout);
                    break;
                case TypeNode.Mod modifier:
                    Visit(modifier.Of, semantic is TypeNode.Mod logicalMod ? logicalMod.Of : semantic, direction, layout);
                    break;
                case TypeNode.Array array:
                    Visit(array.Elem, (semantic as TypeNode.Array)?.Elem, direction,
                        layout == ArrayWitnessDemand.Value ? ArrayWitnessDemand.Shape : layout);
                    break;
                case TypeNode.Fqn { Args.Length: > 0 } head:
                    var physicalHead = projection.NativeArgumentOwner(head);
                    var logicalHead = projection.NativeArgumentOwner(semantic as TypeNode.Fqn);
                    var sameOwner = logicalHead != null && (physicalHead == logicalHead ||
                        refs.PhysicalOwnerDefinition(logicalHead) is { } definition && refs.PhysicalOwnerDefinition(physicalHead) == definition);
                    var (native, exact) = projection.NativeArgumentLayout(sameOwner ? logicalHead : physicalHead);
                    var logicalArgs = !sameOwner ? null : native && !exact
                        ? refs.AliasTargetArguments(logicalHead) : logicalHead.Args;
                    var logicalFrame = sameOwner && !native ? projection.ClassApplicationLayout(logicalHead) : null;
                    var childLayout = native ? exact ? ArrayWitnessDemand.Exact : ArrayWitnessDemand.Shape
                        : layout == ArrayWitnessDemand.Value ? ArrayWitnessDemand.Value : ArrayWitnessDemand.Shape;
                    for (var i = 0; i < head.Args.Length; i++)
                    {
                        var sign = native ? refs.PhysicalOwnerTypeParameterVariance(physicalHead, head.Args.Length, i) switch {
                            "out" => direction, "in" => -direction, _ => 0
                        } : layout == ArrayWitnessDemand.Value ? direction : 0;
                        var sourceIndex = logicalFrame?.PhysicalArity == head.Args.Length && logicalFrame.SourceArity == logicalArgs?.Length
                            ? logicalFrame.PhysicalSlot(i).SourceIndex : i;
                        Visit(head.Args[i], logicalArgs?.ElementAtOrDefault(sourceIndex), sign, childLayout);
                    }
                    break;
            }
        }

        if (selected?.Source is BirFunctionDeclaration local)
        {
            // The selected source row may not have passed the body walk yet.
            // Apply the same signature-slot projection before querying it.
            var facts = SourceTypeSlotFacts(local, projection, false, state.LocalClrAliases);
            TypeNode Project(TypeNode t, string field) => projection.Rewrite(t, BoundTypeSlot(facts, field),
                preserveArrayShape: NativeArrayTypeSlot(facts, field));
            foreach (var p in local.Params.OrEmpty())
                Visit(Project(p.Type.OrDefault(), "params"), p.KotlinType.OrDefault() ?? p.Type.OrDefault(), 1);
            Visit(Project(local.Ret.OrDefault(), "ret"), local.RetKotlinType.OrDefault() ?? local.Ret.OrDefault(), -1);
            var parameters = local.TypeParams.OrEmpty();
            for (var i = 0; i < parameters.Length; i++)
                foreach (var bound in parameters[i].Constraints.OrEmpty())
                    Visit(projection.Rewrite(bound, state.Demand.NativeProofs.IsPhysicalConstraint(selected, i, bound)), bound, 0);
        }
        else
        {
            var physical = refs.PhysicalDeclarationSignature(identity);
            var logical = refs.KotlinValueSignature(identity);
            for (var i = 0; i < physical.Parameters?.Length; i++)
                Visit(physical.Parameters[i], logical.Parameters?.ElementAtOrDefault(i), 1);
            Visit(physical.Return, logical.Return, -1);
            foreach (var parameter in refs.PhysicalMethodTypeParametersInPhysicalFrame(identity) ?? [])
                foreach (var bound in parameter.Constraints.OrEmpty())
                    Visit(bound, null, 0);
        }
        return demand;
    }

    internal static TypeNode SourceSelectedOwner(BirGraphValue node) => node switch {
        BirCallStatic value => value.CalleeOwner.OrDefault() ?? value.OwnerType.OrDefault() ?? value.Owner.OrDefault(),
        BirCallInstance value => value.OwnerType.OrDefault(), BirNewDelegate value => value.CalleeOwner.OrDefault(),
        BirGenericInstance value => value.Type.OrDefault(), BirGenericStatic value => value.Type.OrDefault(),
        BirNewBoundDelegate value => value.CalleeOwner.OrDefault() ?? value.OwnerType.OrDefault(),
        BirConstrainedCall value => value.Iface.OrDefault(), _ => null,
    };

    static IBirExpression[] SourceArguments(BirGraphValue node) => node switch {
        BirCallStatic value => value.Args.OrDefault(), BirCallInstance value => value.Args.OrDefault(),
        BirNew value => value.Args.OrDefault(), BirNewClr value => value.Args.OrDefault(),
        BirGenericInstance value => value.Args.OrDefault(), BirGenericStatic value => value.Args.OrDefault(),
        BirNativeInstance value => value.Args.OrDefault(), BirNativeStatic value => value.Args.OrDefault(), _ => null,
    };

    static bool IsSourceInnerOuterSlot(BirGraphValue node, int index, SourceRewriteState state)
        => index == 0 && node is BirNew construction && construction.Type.OrDefault() is TypeNode.Fqn owner
            && (LocalInnerDeclaration(owner, state) != null || IsReferencedInnerDeclaration(owner, state));

    static IBirTypeDeclaration LocalInnerDeclaration(TypeNode.Fqn owner, SourceRewriteState state)
        => owner.DeclarationAssembly == null && state.Definition(owner.Name) is { } declaration
            && declaration.Mods.OrDefault()?.Inner.OrDefault() == true ? declaration : null;

    static bool IsReferencedInnerDeclaration(TypeNode.Fqn owner, SourceRewriteState state)
        => owner.KotlinAssembly != null && state.References.TryInnerCapturedOwner(owner, out _, out _);

    static bool IsLocalSharedOuter(TypeNode.Fqn owner, SourceRewriteState state)
        => owner.DeclarationAssembly == null && state.SharedOuters.Contains(owner.Name);

    static (TypeNode Type, IBirExpression Operand, bool Exact) SourceRuntimeOperation(BirGraphValue node) => node switch {
        BirCast value => (value.Type.OrDefault(), value.E.OrDefault(), value._exactBridgeCast.OrDefault()),
        BirInstanceOrNull value => (value.Type.OrDefault(), value.E.OrDefault(), false),
        BirIsInstance value => (value.Type.OrDefault(), value.E.OrDefault(), value.ExactDispatchOwner),
        BirClassReference value => (value.Type.OrDefault(), null, false), _ => (null, null, false),
    };

    static BirGraphSlot SourceRuntimeOperandSlot(BirGraphValue node) => node switch {
        BirCast value => new(() => (BirGraphValue)value.E.Value, replacement => value.E = OptionalField<IBirExpression>.Of((IBirExpression)replacement)),
        BirInstanceOrNull value => new(() => (BirGraphValue)value.E.Value, replacement => value.E = OptionalField<IBirExpression>.Of((IBirExpression)replacement)),
        _ => throw new InvalidOperationException("Runtime operand does not belong to an owning cast"),
    };

    static void RewriteSourceRuntimeClassifier(BirGraphValue node, TypeNode.Fqn thisType, SourceRewriteState state)
    {
        var (target, _, exact) = SourceRuntimeOperation(node);
        var classifier = node is BirClassReference reference && reference.KotlinClassifierRef.OrDefault();
        TypeNode physical = null;
        if (classifier && state.References.UnsignedView(StripSourceNullability(target)) is { } unsignedView)
            physical = state.References.UnsignedCarrier(unsignedView);
        else if (classifier && StripSourceNullability(target) is TypeNode.Fqn foreign
            && ForeignStarProjectionBinding.OpenClassifierType(foreign, state.References) is { } open)
        {
            physical = open;
            ForeignStarProjectionBinding.RequireRuntimeFallback();
        }
        else if (!exact && (node is BirCast or BirIsInstance or BirInstanceOrNull || classifier)
            && StripSourceNullability(target) is TypeNode.Fqn { Args: { } } application
            && state.Projection.TryExistentialCarrier(application, out var carrier)
            && (node is BirIsInstance || classifier || !IsSourceConstructedUpcast(node, application, thisType, state)))
            physical = ReplaceProjectionCore(target, application, carrier);
        if (physical == null) return;
        switch (node)
        {
            case BirCast cast:
                cast.Type = BirGraphValue.CopyType(physical);
                if (cast.Sty.HasValue && StripSourceNullability(target) is TypeNode.Fqn source)
                    cast.Sty = ReplaceProjectionCore(cast.Sty.Value, source, StripSourceNullability(physical));
                break;
            case BirInstanceOrNull value: value.Type = BirGraphValue.CopyType(physical); break;
            case BirIsInstance value: value.Type = BirGraphValue.CopyType(physical); break;
            case BirClassReference value: value.Type = BirGraphValue.CopyType(physical); break;
        }
    }

    static bool IsSourceConstructedUpcast(BirGraphValue cast, TypeNode.Fqn target, TypeNode.Fqn thisType, SourceRewriteState state)
    {
        var operand = SourceRuntimeOperation(cast).Operand;
        var source = operand switch {
            BirThis => thisType, BirCast value => value.Type.OrDefault(), BirIsInstance value => value.Type.OrDefault(),
            BirCallInstance value => value.DynRet.OrDefault() ?? value.Sty.OrDefault(),
            BirCallStatic value => value.DynRet.OrDefault() ?? value.Sty.OrDefault(),
            _ => BirNodeType.Of(operand as BirGraphNode),
        };
        if (target.Args is not { } arguments || arguments.Any(ContainsExplicitExistential)
            || StripSourceNullability(source) is not TypeNode.Fqn application) return false;
        var projected = state.ProjectArguments(application, target);
        return projected != null && projected.Count == arguments.Length
            && projected.Select(SupertypeGraph.TypeKey).SequenceEqual(arguments.Select(SupertypeGraph.TypeKey));
    }
}
