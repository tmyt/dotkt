using System;
using System.Collections.Generic;
using System.Linq;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class CollectionHelperBinding
{
    static TypeNode ReceiverPreferenceType => new TypeNode.Nullable(new TypeNode.Fqn("kotlin.Any"));

    // After semantic capture: this is a physical parameter, never a Kotlin
    // source occurrence. Allocate it before the module indexes physical slots.
    internal static void AllocateReceiverViews(IEnumerable<BirFileDeclaration> files)
    {
        foreach (var file in files)
            foreach (var method in file.Methods.OrEmpty())
                if (method.CollectionReceiverView.OrDefault())
                    method.Params = method.Params.Value.Append(new BirParameter {
                        Name = "$collectionView", Type = ReceiverPreferenceType,
                    }).ToArray();
    }

    // Default bodies are opaque during Apply. Bind them when their actual
    // occurrence enters the consumer's graph, including relocated helpers.
    internal static void BindMaterializedReceiverViews(BirGraphValue root, ReferenceMetadataIndex references)
        => root.Visit(node => SupplyReceiverView(node, null, references));

    static IBirExpression Preference(TypeNode.Fqn view, ReferenceMetadataIndex references, string native,
        MemberCallSubstitution.CollectionOperationPhase phase)
        => MemberCallSubstitution.CollectionPreferenceType(view, references, native, phase) is { } type
            ? new BirClassReference { Type = type } : UnknownPreference();

    static void SupplyReceiverView(BirGraphValue node, CollectionSourceContext context, ReferenceMetadataIndex references)
    {
        IBirExpression Argument(IBirExpression receiver, TypeNode.Fqn view)
            => context?.ReceiverPreference(receiver) ?? Preference(view, references, MemberCallSubstitution.ReadOnlyCollectionView,
                MemberCallSubstitution.CollectionOperationPhase.Source);
        static OptionalField<TypeNode[]> Extend(OptionalField<TypeNode[]> types) =>
            types.HasValue ? types.Value.Append(ReceiverPreferenceType).ToArray() : default(OptionalField<TypeNode[]>);

        switch (node)
        {
            case BirCallStatic call when call.CollectionReceiverView.OrDefault() is TypeNode.Fqn view:
                call.Args = call.Args.Value.Append(Argument(call.Args.Value[0], view)).ToArray();
                call.Sig = Extend(call.Sig);
                call.ShapeTypes = Extend(call.ShapeTypes);
                call.ArgTypes = Extend(call.ArgTypes);
                call.CollectionReceiverView = default;
                break;
            case BirCallInline inline when inline.CollectionReceiverView.OrDefault() is TypeNode.Fqn view:
                inline.Args = inline.Args.OrEmpty().Append(Argument(inline.Recvs.Value.Extension.Value, view)).ToArray();
                inline.Pc = inline.Pc.Value + 1;
                if (inline.PreparedDefaults.HasValue)
                    inline.PreparedDefaults = inline.PreparedDefaults.Value.Append(null).ToArray();
                inline.CollectionReceiverView = default;
                break;
        }
    }

    internal static void Apply(IReadOnlyList<BirFileDeclaration> roots, ReferenceMetadataIndex references,
        IReadOnlyDictionary<string, string> aliases, SourceCollectionInputs captured,
        IReadOnlySet<string> localDeclarationIds = null,
        Func<string, SourceModuleIndex.Declaration?> selectedDeclaration = null)
    {
        bool HasAlias(TypeNode.Fqn owner) => owner.DeclarationAssembly == null && owner.ProducerRelative != true
            ? aliases.ContainsKey(owner.Name) : references?.TryResolveClrOwner(owner, out _, out _) == true;
        bool IsInterface(TypeNode.Fqn owner) => owner.DeclarationAssembly == null && owner.ProducerRelative != true
            && captured.Definitions.TryGetValue(owner.Name, out var definition) ? definition.Kind == "interface"
            : references != null && references.TryResolveClrOwner(owner, out _, out var referenceKind) && referenceKind == "interface";
        var writes = new SourceGraphRewrite.LocalWrites(roots);
        BirGraphValue Walk(BirGraphValue node, CollectionSourceContext context)
        {
            if (node == null || node is IBirExecutablePayload or BirAttribute or BirOverride) return node;
            context.VisitChildren(node, (slot, scope) => slot.Replace(Walk(slot.Value, scope)), writes, references);
            SupplyReceiverView(node, context, references);
            if (node is not BirCallInstance operation || operation.ClrOwnerResolved.OrDefault()
                || operation.OwnerType.OrDefault() is not TypeNode.Fqn owner || !operation.Args.HasValue) return node;
            if (ProjectedNativeIterator.Selection(operation) != null) return operation;
            bool rebindOverride = false;
            BirOverride adapter = null;
            string protocolMember = null;
            var erasedQuery = KotlinCollectionSlotSynthesis.ErasedQuery(references, operation.Overrides.OrEmpty());
            var selectedPublicSlot = operation.Overrides.OrEmpty().SingleOrDefault(edge => edge.SelectedPublicDeclaration.OrDefault());
            var selectedDeclarationId = operation.DeclarationId.OrDefault()
                ?? selectedPublicSlot?.DeclarationId.OrDefault();
            // An inherited call can have no distinct declaration on the
            // receiver. Its selected public edge owns the aliased ABI, not
            // a method chosen by spelling on the receiver's physical type.
            var selectedAliasedSlot = !operation.DeclarationId.HasValue
                && selectedPublicSlot?.Owner.OrDefault() is TypeNode.Fqn declaring && HasAlias(declaring)
                ? selectedPublicSlot : null;
            bool SelectsAuthoredBody() => erasedQuery == null
                && MemberCallSubstitution.IsSelectedAuthoredDeclaration(
                selectedDeclarationId, operation.TypeArgs.OrEmpty().Length,
                references, localDeclarationIds);
            var aliasedOwner = HasAlias(owner);
            var interfaceOwner = aliasedOwner && IsInterface(owner);
            // A selected class body is hoisted to the class alias helper. Its
            // override edge is not permission to substitute interface dispatch.
            if (aliasedOwner && !interfaceOwner && erasedQuery == null
                && references?.SelectsAliasHelperBody(selectedDeclarationId, owner.Name) == true) return operation;
            if (!operation.Super.OrDefault() && !interfaceOwner)
            {
                TypeNode[] frame = null;
                TypeNode.Fqn ApplyOwner(TypeNode.Fqn application) => (TypeNode.Fqn)SupertypeGraph.SubstOwnerTvs(application,
                    frame ??= captured.Applications.DeclarationArguments(owner) ?? Array.Empty<TypeNode>());
                // This view chooses an adapter, not a new target for the
                // original call. Only a bound helper may replace the operation.
                if (erasedQuery is { } query)
                {
                    owner = ApplyOwner(query.Owner);
                    protocolMember = query.Role.Member;
                    rebindOverride = true;
                }
                else if (selectedAliasedSlot != null)
                {
                    owner = ApplyOwner((TypeNode.Fqn)selectedAliasedSlot.Owner.Value);
                    adapter = selectedAliasedSlot;
                    rebindOverride = true;
                }
                else if (SelectedSupplementalSlot(references, operation.Overrides.OrEmpty(), ApplyOwner, SelectsAuthoredBody) is { } supplemental)
                {
                    owner = supplemental.Owner;
                    protocolMember = supplemental.Member;
                    rebindOverride = true;
                }
            }
            var arguments = operation.Args.Value;
            SourceHelperCall request;
            // An imported CLR iterator has a selected protocol. Without an alias or
            // that protocol, the chosen Kotlin call is not a request for an adapter.
            if (!HasAlias(owner)) return operation;
            var member = protocolMember ?? context.SelectedMember(operation, owner, adapter);
            if (member == null) return operation;
            if (owner.Name is "kotlin.collections.Map" or "kotlin.collections.MutableMap")
            {
                var helper = MemberCallSubstitution.MapDefaultHelper(member,
                    operation.PropertyAccessor.OrDefault() ?? operation.Prop.OrDefault(), arguments.Length,
                    owner.Name == "kotlin.collections.MutableMap");
                if (helper == null || owner.Args is not { Length: 2 }) return operation;
                const MemberCallSubstitution.CollectionOperationPhase phase = MemberCallSubstitution.CollectionOperationPhase.Source;
                var typeArguments = MemberCallSubstitution.MapTypeArguments(owner, context.Receiver(operation.Recv.OrDefault()),
                    context.Constraints, references, phase);
                var operands = new List<IBirExpression> { operation.Recv.OrDefault()
                    ?? throw new InvalidOperationException("Map member has no receiver") };
                operands.AddRange(arguments);
                operands.Add(MemberCallSubstitution.StaticMapPreferenceValue(owner, references, phase, ordinaryArguments: typeArguments));
                if (helper == "clrMapPutAll")
                {
                    var source = MemberCallSubstitution.CollectionMapBound(context.Receiver(arguments[0]), context.Constraints);
                    operands.Add(source == null ? UnknownPreference()
                        : MemberCallSubstitution.StaticMapPreferenceValue(source, references, phase));
                }
                request = new(HelperOwner, helper, MemberCallSubstitution.MapHelperTypes(helper),
                    operands.ToArray(), null, typeArguments);
            }
            else
            {
                if (!IsInterface(owner) || !(owner.Name.StartsWith("kotlin.collections.", StringComparison.Ordinal)
                    || owner.Name == "kotlin.sequences.Sequence")) return operation;
                var receiver = context.Receiver(operation.Recv.OrDefault());
                var element = MemberCallSubstitution.CollectionElement(owner, receiver, context.Constraints, references);
                var variances = owner.DeclarationAssembly == null && owner.ProducerRelative != true
                    ? captured.Variances.GetValueOrDefault(owner.Name) : null;
                var projected = MemberCallSubstitution.ProjectedCollectionReceiver(owner, receiver, false, context.Constraints, references, variances);
                var preferred = context.PreferredView(operation.Recv.OrDefault(), owner, references);
                var plan = MemberCallSubstitution.SelectCollectionMutation(member, arguments.Length, owner,
                    element, projected, preferred, operation.DynRet.OrDefault() ?? operation.Ret.OrDefault())
                    ?? MemberCallSubstitution.SelectCollectionDefault(member, operation.Prop.OrDefault(), arguments.Length,
                        operation.Recv.HasValue, owner, element, projected, preferred);
                if (plan == null) return operation;
                request = DescribeCollectionOperation(plan, operation, references, MemberCallSubstitution.CollectionOperationPhase.Source, context);
            }
            var call = captured.Helpers.Create(request, out var declared);
            // This binding preserves the source result; representation demand
            // and physical frame materialization have not run yet.
            var result = OptionalField<TypeNode>.Of(operation.Sty.OrDefault() ?? operation.Ret.OrDefault());
            if (rebindOverride && result.OrDefault() is { } expected && declared != null) {
                var returned = TypedExecutableFrames.SubstituteType(declared, call.TypeArgs.Value,
                    call.TypeArgs.Value.Length, null, false);
                if (returned != expected) {
                    // The helper implements the base slot. A call through the authored override
                    // has its own static result; adapt the value, not the helper signature.
                    call.Ret = returned;
                    call.Sty = returned;
                    return new BirCast { Type = expected, E = call };
                }
            }
            // Erased queries and incompatible platform-result adaptation own
            // independent boundaries. Protect the authored slot only after
            // those decisions, not instead of their checked value contracts.
            if (rebindOverride && SelectsAuthoredBody()) return operation;
            call.Ret = result;
            call.Sty = result;
            return call;
        }
        foreach (var root in roots) Walk(root, new CollectionSourceContext(selectedDeclaration));
    }

    static (TypeNode.Fqn Owner, string Member)? SelectedSupplementalSlot(ReferenceMetadataIndex refs,
        IEnumerable<BirOverride> overrides, Func<TypeNode.Fqn, TypeNode.Fqn> applyOwner, Func<bool> selectsAuthoredBody)
    {
        if (refs == null) return null;
        var slots = refs.CollectionProtocols.Reached(overrides).Where(selected =>
                !KotlinCollectionSlotSynthesis.IsMapRole(selected.Role)
                && KotlinCollectionSlotSynthesis.IsSupplemental(selected.Role))
            .Select(selected => (Owner: applyOwner(selected.Owner), Member: selected.Role.Member, Id: selected.Identity))
            .DistinctBy(slot => (slot.Owner, slot.Id)).Take(2).ToArray();
        if (slots.Length == 0) return null;
        if (slots is [var selected] && selected is { Id: not null, Owner.Args: [not null] })
            return (selected.Owner, selected.Member);
        // Multiple obligations do not select an adapter or displace a call to
        // an independently selected authored body.
        if (slots.Length > 1 && selectsAuthoredBody()) return null;
        throw new InvalidOperationException("bir2cir: collection adapter requires one selected supplemental declaration and application");
    }

    internal static SourceHelperCall DescribeCollectionOperation(MemberCallSubstitution.CollectionOperationPlan plan, BirCallInstance operation,
        ReferenceMetadataIndex references, MemberCallSubstitution.CollectionOperationPhase phase, CollectionSourceContext context = null)
    {
        IBirExpression Operand(IBirExpression expression) => phase == MemberCallSubstitution.CollectionOperationPhase.Source
            ? expression : (IBirExpression)((BirGraphValue)expression).DeepClone();
        var operands = new List<IBirExpression>();
        if (operation.Recv.HasValue) operands.Add(Operand(operation.Recv.Value));
        if (plan.NativePreference != null)
            operands.Add((plan.Family == 0 ? context?.ReceiverPreference(operation.Recv.OrDefault()) : null)
                ?? Preference(plan.PreferenceView, references, plan.NativePreference, phase));
        if (plan.Family is int family)
            operands.Add(new BirConstant { Type = new TypeNode.Fqn("kotlin.Int"), Value = new BirLiteral.IntegerLiteral(family) });
        operands.AddRange(operation.Args.OrEmpty().Select(Operand));
        if (plan.DefaultIndex)
            operands.Add(new BirConstant { Type = new TypeNode.Fqn("int"), Value = new BirLiteral.IntegerLiteral(0) });
        return new(plan.Owner, plan.Method, MemberCallSubstitution.CollectionOperationTypes(plan),
            operands.ToArray(), plan.Result, plan.Element == null ? [] : [plan.Element]);
    }

    internal static BirCallStatic CreatePhysicalCollectionOperation(MemberCallSubstitution.CollectionOperationPlan plan,
        BirCallInstance operation, ReferenceMetadataIndex references, CollectionSourceContext context, ValueTypeOracle isValue = null)
    {
        var request = DescribeCollectionOperation(plan, operation, references, MemberCallSubstitution.CollectionOperationPhase.Physical);
        if (plan.Owner == "kotlin.collections.ClrIteratorBridgeKt")
        {
            // The producer's iterator bridge retains T at the call site, but
            // the selected physical declaration uses object and the stdlib
            // iterator carrier, not a signature reconstructed from the receiver.
            var carrier = new TypeNode.Fqn("kotlin.collections.Iterator$star") { ProducerRelative = true };
            var semanticTwin = new TypeNode.Fn(false, carrier, [new TypeNode.Fqn("kotlin.Any")]);
            var physical = new TypeNode.Fn(false, carrier, [new TypeNode.Fqn("System.Object")]);
            return LocalRuntimeStaticCalls.KotlinGenericCall(plan.Owner, plan.Method, semanticTwin, physical,
                [plan.Element], carrier with { ProducerRelative = null }, request.Arguments);
        }
        return MemberCallSubstitution.CreatePhysicalHelper(request, references, context, isValue);
    }

    static BirConstant UnknownPreference() => new() {
        Type = new TypeNode.Nullable(new TypeNode.Fqn("object")), Value = new BirLiteral.NullLiteral(),
    };
}
