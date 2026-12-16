using System;
using System.Collections.Generic;
using System.Linq;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class CollectionHelperBinding
{
    internal static void Apply(IReadOnlyList<BirFileDeclaration> roots, ReferenceMetadataIndex references,
        IReadOnlyDictionary<string, string> aliases, SourceCollectionInputs captured,
        IReadOnlySet<string> localDeclarationIds = null)
    {
        bool HasAlias(TypeNode.Fqn owner) => owner.DeclarationAssembly == null && owner.ProducerRelative != true
            ? aliases.ContainsKey(owner.Name) : references?.TryResolveClrOwner(owner, out _, out _) == true;
        bool IsInterface(TypeNode.Fqn owner) => owner.DeclarationAssembly == null && owner.ProducerRelative != true
            && captured.Kinds.TryGetValue(owner.Name, out var kind) ? kind == "interface"
            : references != null && references.TryResolveClrOwner(owner, out _, out var referenceKind) && referenceKind == "interface";
        BirGraphValue Walk(BirGraphValue node, CollectionSourceContext context)
        {
            if (node == null || node is IBirExecutablePayload or BirAttribute or BirOverride) return node;
            context = context.Extend(node);
            node.VisitChildSlots(slot => slot.Replace(Walk(slot.Value, context)));
            if (node is not BirCallInstance operation || operation.ClrOwnerResolved.OrDefault()
                || operation.OwnerType.OrDefault() is not TypeNode.Fqn owner || !operation.Args.HasValue) return node;
            if (ProjectedNativeIterator.Selection(operation) != null) return operation;
            bool rebindOverride = false;
            var member = operation.Method.OrDefault();
            var erasedQuery = KotlinCollectionSlotSynthesis.ErasedQueryOverride(operation);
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
                TypeNode.Fqn ApplyOwner(BirOverride edge) => (TypeNode.Fqn)SupertypeGraph.SubstOwnerTvs(edge.Owner.Value,
                    frame ??= captured.Applications.DeclarationArguments(owner) ?? Array.Empty<TypeNode>());
                // This view chooses an adapter, not a new target for the
                // original call. Only a bound helper may replace the operation.
                var selected = erasedQuery ?? selectedAliasedSlot;
                if (selected != null)
                {
                    owner = ApplyOwner(selected);
                    member = selected.Member.Value;
                    rebindOverride = true;
                }
                else if (SelectedSupplementalSlot(operation.Overrides.OrEmpty(), ApplyOwner, SelectsAuthoredBody) is { } supplemental)
                {
                    owner = supplemental.Owner;
                    member = supplemental.Member;
                    rebindOverride = true;
                }
            }
            var arguments = operation.Args.Value;
            BirCallStatic call;
            // An imported CLR iterator has a selected protocol. Without an alias or
            // that protocol, the chosen Kotlin call is not a request for an adapter.
            if (!HasAlias(owner)) return operation;
            if (owner.Name is "kotlin.collections.Map" or "kotlin.collections.MutableMap")
            {
                var helper = MemberCallSubstitution.MapDefaultHelper(member,
                    operation.PropertyAccessor.OrDefault() ?? operation.Prop.OrDefault(), arguments.Length,
                    owner.Name == "kotlin.collections.MutableMap");
                if (helper == null || owner.Args is not { Length: 2 }) return operation;
                var (key, value) = MemberCallSubstitution.MapTypeArguments(owner, context.Receiver(operation.Recv.OrDefault()),
                    context.Constraints, references);
                var operands = new List<IBirExpression> { operation.Recv.OrDefault()
                    ?? throw new InvalidOperationException("Map member has no receiver") };
                operands.AddRange(arguments);
                operands.Add(MemberCallSubstitution.StaticMapPreferenceValue(new TypeNode.Fqn(owner.Name, new[] { key, value }), references,
                    MemberCallSubstitution.CollectionOperationPhase.Source));
                if (helper == "clrMapPutAll")
                {
                    var source = MemberCallSubstitution.CollectionMapBound(context.Receiver(arguments[0]), context.Constraints);
                    operands.Add(source == null ? UnknownPreference()
                        : MemberCallSubstitution.StaticMapPreferenceValue(source, references, MemberCallSubstitution.CollectionOperationPhase.Source));
                }
                call = new BirCallStatic {
                    Owner = new TypeNode.Fqn(HelperOwner), Method = helper, Sig = MemberCallSubstitution.MapHelperTypes(helper),
                    TypeArgs = new[] { key, value }, Args = operands.ToArray(),
                };
            }
            else
            {
                if (!IsInterface(owner) || !(owner.Name.StartsWith("kotlin.collections.", StringComparison.Ordinal)
                    || owner.Name == "kotlin.sequences.Sequence")) return operation;
                var receiver = context.Receiver(operation.Recv.OrDefault());
                var element = MemberCallSubstitution.CollectionElement(owner, receiver, context.Constraints, references);
                var projected = MemberCallSubstitution.ProjectedCollectionReceiver(owner, receiver, false, context.Constraints, references);
                var preferred = operation.Recv.OrDefault() is BirLocal { Name.HasValue: true } local
                    && captured.ClosedViews.TryGetValue(local.Name.Value, out var exact) && exact.Name == owner.Name ? exact : null;
                var plan = MemberCallSubstitution.SelectCollectionMutation(member, arguments.Length, owner,
                    element, projected, preferred, operation.DynRet.OrDefault() ?? operation.Ret.OrDefault())
                    ?? MemberCallSubstitution.SelectCollectionDefault(member, operation.Prop.OrDefault(), arguments.Length,
                        operation.Recv.HasValue, owner, element, projected, preferred);
                if (plan == null) return operation;
                call = RenderCollectionOperation(plan, operation, references, MemberCallSubstitution.CollectionOperationPhase.Source);
            }
            call.TypeArgs = call.TypeArgs.Value.Select(SourceHelperBinder.SourceArgument).ToArray();
            var declaration = captured.Helpers.Select(((TypeNode.Fqn)call.Owner.Value).Name,
                call.Method.Value, call.TypeArgs.Value.Length, call.Sig.Value);
            call.DeclarationId = declaration.Identity;
            // This binding preserves the source result; representation demand
            // and physical frame materialization have not run yet.
            var result = OptionalField<TypeNode>.Of(operation.Sty.OrDefault() ?? operation.Ret.OrDefault());
            if (rebindOverride && result.OrDefault() is { } expected && declaration.Result is { } declared) {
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
        foreach (var root in roots) Walk(root, new CollectionSourceContext());
    }

    static (TypeNode.Fqn Owner, string Member)? SelectedSupplementalSlot(IEnumerable<BirOverride> overrides,
        Func<BirOverride, TypeNode.Fqn> applyOwner, Func<bool> selectsAuthoredBody)
    {
        var slots = overrides.Where(marker =>
                !KotlinCollectionSlotSynthesis.IsMapContractOwner((marker.Owner.OrDefault() as TypeNode.Fqn)?.Name)
                && KotlinCollectionSlotSynthesis.OwnsSupplementalOverride(marker))
            .Select(marker => (Owner: applyOwner(marker), Member: marker.Member.Value, Id: marker.DeclarationId.OrDefault()))
            .DistinctBy(slot => (slot.Owner, slot.Id)).Take(2).ToArray();
        if (slots.Length == 0) return null;
        if (slots is [var selected] && selected is { Id: not null, Owner.Args: [not null] })
            return (selected.Owner, selected.Member);
        // Multiple obligations do not select an adapter or displace a call to
        // an independently selected authored body.
        if (slots.Length > 1 && selectsAuthoredBody()) return null;
        throw new InvalidOperationException("bir2cir: collection adapter requires one selected supplemental declaration and application");
    }

    internal static BirCallStatic RenderCollectionOperation(MemberCallSubstitution.CollectionOperationPlan plan, BirCallInstance operation,
        ReferenceMetadataIndex references, MemberCallSubstitution.CollectionOperationPhase phase)
    {
        IBirExpression Operand(IBirExpression expression) => phase == MemberCallSubstitution.CollectionOperationPhase.Source
            ? expression : (IBirExpression)((BirGraphValue)expression).DeepClone();
        var operands = new List<IBirExpression>();
        if (operation.Recv.HasValue) operands.Add(Operand(operation.Recv.Value));
        if (plan.NativePreference != null)
            operands.Add(MemberCallSubstitution.CollectionPreferenceType(plan.PreferenceView, references, plan.NativePreference,
                phase) is { } preference
                ? new BirClassReference { Type = preference } : UnknownPreference());
        if (plan.Family is int family)
            operands.Add(new BirConstant { Type = new TypeNode.Fqn("kotlin.Int"), Value = new BirLiteral.IntegerLiteral(family) });
        operands.AddRange(operation.Args.OrEmpty().Select(Operand));
        if (plan.DefaultIndex)
            operands.Add(new BirConstant { Type = new TypeNode.Fqn("int"), Value = new BirLiteral.IntegerLiteral(0) });
        if (phase == MemberCallSubstitution.CollectionOperationPhase.Physical && plan.Owner == "kotlin.collections.ClrIteratorBridgeKt")
        {
            // The producer's iterator bridge retains T at the call site, but
            // the selected physical declaration uses object and the stdlib
            // iterator carrier, not a signature reconstructed from the receiver.
            var carrier = new TypeNode.Fqn("kotlin.collections.Iterator$star") { ProducerRelative = true };
            var semanticTwin = new TypeNode.Fn(false, carrier, [new TypeNode.Fqn("kotlin.Any")]);
            var physical = new TypeNode.Fn(false, carrier, [new TypeNode.Fqn("System.Object")]);
            return LocalRuntimeStaticCalls.KotlinGenericCall(plan.Owner, plan.Method, semanticTwin, physical,
                [plan.Element], carrier with { ProducerRelative = null }, operands.ToArray());
        }
        return new BirCallStatic {
            Owner = new TypeNode.Fqn(plan.Owner), Method = plan.Method, Sig = MemberCallSubstitution.CollectionOperationTypes(plan),
            TypeArgs = plan.Element == null ? Array.Empty<TypeNode>() : new[] { plan.Element }, Args = operands.ToArray(),
            Ret = plan.Result == null ? default : OptionalField<TypeNode>.Of(plan.Result),
        };
    }

    static BirConstant UnknownPreference() => new() {
        Type = new TypeNode.Nullable(new TypeNode.Fqn("object")), Value = new BirLiteral.NullLiteral(),
    };
}
