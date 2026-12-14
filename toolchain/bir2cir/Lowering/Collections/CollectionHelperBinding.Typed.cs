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
        BirGraphValue Walk(BirGraphValue node, CollectionSourceContext context, TypeNode.Fqn lexicalBase = null)
        {
            if (node == null || node is IBirExecutablePayload or BirAttribute or BirOverride) return node;
            context = context.Extend(node);
            if (node is IBirTypeDeclaration type) lexicalBase = type.Base.OrDefault() as TypeNode.Fqn;
            node.VisitChildSlots(slot => slot.Replace(Walk(slot.Value, context, lexicalBase)));
            if (node is not BirCallInstance operation || operation.ClrOwnerResolved.OrDefault()
                || operation.OwnerType.OrDefault() is not TypeNode.Fqn owner || !operation.Args.HasValue) return node;
            if (ProjectedNativeIterator.Selection(operation) != null) return operation;
            bool rebindOverride = false;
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
            bool PreserveAuthored() => rebindOverride && erasedQuery == null
                && MemberCallSubstitution.IsSelectedAuthoredDeclaration(
                selectedDeclarationId, operation.TypeArgs.OrEmpty().Length,
                references, localDeclarationIds);
            var aliasedOwner = HasAlias(owner);
            var interfaceOwner = aliasedOwner && IsInterface(owner);
            // A selected class body is hoisted to the class alias helper. Its
            // override edge is not permission to substitute interface dispatch.
            if (aliasedOwner && !interfaceOwner && erasedQuery == null
                && references?.SelectsAliasHelperBody(selectedDeclarationId, owner.Name) == true) return operation;
            if (!operation.Super.OrDefault() && !interfaceOwner
                && (erasedQuery ?? selectedAliasedSlot
                    ?? operation.Overrides.OrEmpty().FirstOrDefault(marker =>
                        !KotlinCollectionSlotSynthesis.IsMapContractOwner((marker.Owner.OrDefault() as TypeNode.Fqn)?.Name)
                        && KotlinCollectionSlotSynthesis.OwnsSupplementalOverride(marker))) is { } selected)
            {
                owner = (TypeNode.Fqn)SupertypeGraph.SubstOwnerTvs(selected.Owner.Value,
                    captured.Applications.DeclarationArguments(owner) ?? Array.Empty<TypeNode>());
                // Keep the original graph untouched if an owner adjustment is
                // selected without a helper; the returned call owns this copy.
                operation = operation with { OwnerType = owner, Method = selected.Member, DeclarationId = selected.DeclarationId };
                rebindOverride = true;
            }
            var arguments = operation.Args.Value;
            BirCallStatic call;
            if (!HasAlias(owner))
            {
                if (operation.Method.OrDefault() != "iterator" || arguments.Length != 0) return operation;
                var protocol = MemberCallSubstitution.ResolveIteratorProtocol(owner, captured.DeclaredIterators,
                    captured.Definitions, references, aliases, out var enumeratorOwner, sourceFrames: true);
                var plan = MemberCallSubstitution.SelectMissingCollectionIterator(operation.Method.OrDefault(), arguments.Length,
                    protocol, KotlinPropertyAccessors.HasIdentity(operation.PropertyName.OrDefault(), operation.PropertyAccessor.OrDefault())
                        || operation.Prop.OrDefault() is "get" or "set", operation.TypeArgs.OrEmpty().Length,
                    operation.Sty.OrDefault() ?? operation.Ret.OrDefault(), enumeratorOwner);
                if (plan == null) return operation;
                call = RenderCollectionOperation(plan, operation, references, MemberCallSubstitution.CollectionOperationPhase.Source);
                if (operation.Super.OrDefault() && protocol == MemberCallSubstitution.IteratorProtocol.NonGeneric &&
                    enumeratorOwner == null && plan.Method == "iteratorOverRawEnumerable")
                {
                    var baseOwner = lexicalBase ?? owner;
                    if (operation.Recv.OrDefault() is not BirThis && context.Receiver(operation.Recv.OrDefault()) is TypeNode.Fqn receiver &&
                        captured.Definitions.TryGetValue(receiver.Name, out var host) && host.Base != null)
                        baseOwner = (TypeNode.Fqn)SupertypeGraph.SubstOwnerTvs(host.Base, receiver.Args ?? []);
                    while (captured.Definitions.TryGetValue(baseOwner.Name, out var local) && local.Base != null)
                        baseOwner = (TypeNode.Fqn)SupertypeGraph.SubstOwnerTvs(local.Base, baseOwner.Args ?? []);
                    var (target, targetOwner) = references.RawEnumeratorBaseTarget(baseOwner);
                    var ret = new TypeNode.Fqn("System.Collections.IEnumerator");
                    call.Method = "iteratorOverRawEnumerator";
                    call.Args = new IBirExpression[] { new BirCallInstance {
                        OwnerType = targetOwner, Method = target.Name, Recv = operation.Recv, MemberSignature = Array.Empty<TypeNode>(),
                        Sig = Array.Empty<TypeNode>(), Args = Array.Empty<IBirExpression>(), Ret = ret, MemberReturnType = ret,
                        MemberRef = BirMemberReference.FromPhysical(ClrMemberResolution.MemberRefOf(null, references, target,
                            "method", target.DeclaringType, targetOwner.Args)), ClrOwnerResolved = true,
                        Super = true, Virtual = false, MemberVisibility = target.IsPublic ? "public" : "protected",
                    } };
                }
            }
            else if (owner.Name is "kotlin.collections.Map" or "kotlin.collections.MutableMap")
            {
                var helper = MemberCallSubstitution.MapDefaultHelper(operation.Method.OrDefault(),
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
                var plan = MemberCallSubstitution.SelectCollectionMutation(operation.Method.OrDefault(), arguments.Length, owner,
                    element, projected, preferred, operation.DynRet.OrDefault() ?? operation.Ret.OrDefault())
                    ?? MemberCallSubstitution.SelectCollectionDefault(operation.Method.OrDefault(), operation.Prop.OrDefault(), arguments.Length,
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
            if (PreserveAuthored()) return node;
            call.Ret = result;
            call.Sty = result;
            return call;
        }
        foreach (var root in roots) Walk(root, new CollectionSourceContext());
    }

    internal static BirCallStatic RenderCollectionOperation(MemberCallSubstitution.CollectionOperationPlan plan, BirCallInstance operation,
        ReferenceMetadataIndex references, MemberCallSubstitution.CollectionOperationPhase phase)
    {
        IBirExpression Operand(IBirExpression expression) => phase == MemberCallSubstitution.CollectionOperationPhase.Source
            ? expression : (IBirExpression)((BirGraphValue)expression).DeepClone();
        var operands = new List<IBirExpression>();
        if (operation.Recv.HasValue)
        {
            var receiver = Operand(operation.Recv.Value);
            operands.Add(plan.EnumeratorOwner == null ? receiver : new BirNativeInstance {
                Type = plan.EnumeratorOwner, Method = "GetEnumerator", Recv = OptionalField<IBirExpression>.Of(receiver),
                ArgTypes = Array.Empty<TypeNode>(), Args = Array.Empty<IBirExpression>(),
                Ret = references.PlatformTypeNode("System.Collections.Generic.IEnumerator`1", [plan.Element])
            });
        }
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
            return plan.Element == null
                ? LocalRuntimeStaticCalls.KotlinCall(plan.Owner, plan.Method, semanticTwin, carrier, physical.Params, operands.ToArray())
                : LocalRuntimeStaticCalls.KotlinGenericCall(plan.Owner, plan.Method, semanticTwin, physical,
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
