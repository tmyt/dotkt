using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// A private storage initializer transports its result to the selected
// FieldDef. Keep the store (including initonly) and its control flow in the
// constructor. Only the closed, receiverless result producer may move.
static class NullableStorageInitializers
{
    internal sealed record Operands(TypeNode[] Types, IBirExpression[] Arguments, Action<IBirExpression[]> Substitute);
    internal sealed record Plan(BirGraphValue Owner, IBirExpression Value, Action<OptionalField<IBirExpression>> Replace,
        TypeNode Storage, Operands Inputs)
    {
        internal NullableRepresentationDemand.Variables Demand { get; } = new();
    }

    internal static bool CanTransport(TypeNode storage)
    {
        if (storage == null || SignatureValueTypes.IsVoid(storage)) return false;
        var independent = true;
        BirGraphNameFields.VisitTypeNodes(storage, type => independent &=
            type is not (TypeNode.Tv or TypeNode.ByRef or TypeNode.Ptr or TypeNode.FnPtr));
        return independent;
    }

    // A result join on the way to a selected storage slot transports that
    // slot's type, not the component representation of the chosen arm.
    internal static void ProjectResultType(IBirExpression value, TypeNode storage)
    {
        switch (value)
        {
            case BirConditional branch:
                branch.Type = storage;
                break;
            case BirValueBlock block:
                if (block.Type.HasValue) block.Type = storage;
                if (block.Sty.HasValue) block.Sty = storage;
                break;
        }
    }

    internal static IReadOnlyDictionary<BirGraphValue, Plan> Collect(IReadOnlyList<BirFileDeclaration> roots,
        IReadOnlyDictionary<FieldDefinitionIdentity, TypeNode> storage)
    {
        var plans = new Dictionary<BirGraphValue, Plan>(ReferenceEqualityComparer.Instance);
        if (storage == null || storage.Count == 0) return plans;
        foreach (var owner in NullableRepresentationViews.Owners(roots))
        {
            var selected = owner.Fields.Where(field => field.LocalFieldDefinition != null && storage.ContainsKey(field.LocalFieldDefinition))
                .Select(field => field.LocalFieldDefinition).ToHashSet();
            if (selected.Count == 0) continue;
            foreach (var field in owner.Fields)
                if (field.LocalFieldDefinition is { } slot && selected.Contains(slot))
                    Value(field.Init.OrDefault(), replacement => field.Init = replacement, storage[slot]);
            foreach (var constructor in owner.Constructors)
                foreach (var statement in constructor.PreStmts.OrEmpty().Concat(constructor.Body.OrEmpty()))
                    Stores((BirGraphValue)statement);

            void Stores(BirGraphValue node)
            {
                if (node is IBirExecutablePayload or BirLocalFunction or BirInlineLambda or BirNewSuspendLambda) return;
                if (node.LocalFieldDefinition is { } slot && selected.Contains(slot))
                {
                    switch (node)
                    {
                        case BirSetField { Recv.Value: BirThis } store:
                            Value(store.Value.OrDefault(), replacement => store.Value = replacement, storage[slot]);
                            return;
                        case BirFieldSetExpression { Recv.Value: BirThis } store:
                            Value(store.Value.OrDefault(), replacement => store.Value = replacement, storage[slot]);
                            return;
                    }
                }
                node.VisitOwnChildSlots((_, role, child) => {
                    if (!NullableRepresentationViews.Frozen(role)) Stores(child.Value);
                });
            }

            void Value(IBirExpression value, Action<OptionalField<IBirExpression>> replace, TypeNode physical)
            {
                // Keep each branch and value-block prefix at its original
                // evaluation point, even when the producer itself can move.
                ProjectResultType(value, physical);
                switch (value)
                {
                    case null:
                        return;
                    case BirConditional branch:
                        Value(branch.Then.OrDefault(), v => branch.Then = v, physical);
                        Value(branch.Else.OrDefault(), v => branch.Else = v, physical);
                        return;
                    case BirValueBlock block:
                        Value(block.Result.OrDefault(), v => block.Result = v, physical);
                        return;
                }
                var expression = (BirGraphValue)value;
                if (Inputs(expression) is { } inputs)
                    plans.Add(expression, new(owner.Node, value, replace, physical, inputs));
            }
        }
        return plans;
    }

    // A local use is not necessarily a read. The selected operation can take
    // its address, including for a mutable struct receiver. Leave evaluation
    // of the actual operands at the store and lift the result-producing
    // operation only. Its helper receives values, never copies of locations.
    static Operands Inputs(BirGraphValue expression)
    {
        if (Closed(expression)) return new([], [], null);
        if (ErasedElementValues.SourceAddressParameters(expression)?.Any(type =>
            SignatureValueTypes.Of(type) is TypeNode.ByRef) != false) return null;
        // Constructor argument types are lexical. A static signature is in the
        // selected declaration's frame, not the new helper's lexical frame.
        Operands operands = expression switch {
            BirNew n => new(n.ArgTypes.OrDefault(), n.Args.OrDefault(), args => n.Args = args),
            BirCallStatic s => new(s.Sig.OrDefault()?.Select(type => FBoundStarProjectionErasure.SubstituteDeclarationTypeArguments(
                type, ((s.OwnerType.OrDefault() ?? s.Owner.OrDefault()) as TypeNode.Fqn)?.Args ?? [], s.TypeArgs.OrEmpty())).ToArray(),
                s.Args.OrDefault(), args => s.Args = args),
            _ => null,
        };
        if (operands?.Arguments == null || operands.Types?.Length != operands.Arguments.Length ||
            operands.Types.Any(type => SignatureValueTypes.Of(type) is TypeNode.ByRef)) return null;
        if (!Closed(expression, operands.Arguments)) return null;

        // A formal parameter belongs to the operation, not necessarily to
        // the cut. Leave independent producers with the operation. A closed
        // argument cannot observe or write a constructor-local binding, so
        // plain local reads can cross it. Keep the order of all other
        // observable evaluations, including mutable-location reads.
        var args = operands.Arguments;
        var outside = new List<int>();
        var laterEffect = false;
        for (int i = args.Length - 1; i >= 0; i--)
        {
            var actual = (BirGraphValue)args[i];
            var stable = ValueStability.IsReReadable((actual as BirGraphNode)?.Tag);
            if ((!laterEffect || stable) && Closed(actual)) continue;
            outside.Add(i);
            if (actual is not BirLocal && !stable) laterEffect = true;
        }
        outside.Reverse();
        if (outside.Count == args.Length) return operands;
        return new(outside.Select(i => operands.Types[i]).ToArray(), outside.Select(i => args[i]).ToArray(),
            replacements => {
                var forwarded = args.ToArray();
                for (int i = 0; i < replacements.Length; i++) forwarded[outside[i]] = replacements[i];
                operands.Substitute(forwarded);
            });
    }

    static bool Closed(BirGraphValue expression, IBirExpression[] excluded = null)
    {
        bool closed = true;
        Walk(expression);
        return closed;

        void Walk(BirGraphValue node)
        {
            if (!closed || excluded != null && excluded.Any(arg => ReferenceEquals(node, arg))) return;
            if (node is BirThis or IBirStatement or IBirExecutablePayload or BirReturnExpression or BirCallLocal
                or BirLocalFunctionReference or BirBindingReference or BirByRefOf or BirInlineLambda or BirNewSuspendLambda
                or BirLocal or BirStackAllocation or BirStackGet or BirStackSet or BirStackAsSpan)
            {
                closed = false;
                return;
            }
            node.VisitLocalBindings((_, _) => closed = false);
            node.VisitOwnChildSlots((_, role, child) => {
                if (!NullableRepresentationViews.Frozen(role)) Walk(child.Value);
            });
        }
    }

    internal static void Materialize(IReadOnlyList<NullableRepresentationDemand.SourceOwnerDemand> demands,
        IReadOnlyDictionary<BirGraphValue, Plan> initializers, InnerApplicationOrder order)
    {
        var plansByOwner = initializers.Values.Where(plan => plan.Demand.OwnerOnly && plan.Demand.Count != 0)
            .ToLookup(plan => plan.Owner, ReferenceEqualityComparer.Instance);
        foreach (var owner in demands)
        {
            if (!plansByOwner.Contains(owner.Declaration)) continue;
            var frame = owner.Frame;
            var plans = plansByOwner[owner.Declaration].Where(plan => plan.Demand.Missing("type", frame).Any()).ToArray();
            if (plans.Length == 0) continue;
            var methods = owner.View.Methods.OrEmpty().ToList();
            var names = methods.Select(method => method.Name.OrDefault()).ToHashSet(StringComparer.Ordinal);
            var application = new TypeNode.Fqn(owner.View.Name, Enumerable.Range(0, frame.SourceArity)
                .Select(index => (TypeNode)new TypeNode.Tv("type", index)).ToArray());
            application = application with { Args = order.SemanticArguments(application) };
            var suffix = 0;
            foreach (var plan in plans)
            {
                string name;
                do { name = "$storageInitializer$" + suffix++; } while (!names.Add(name));
                var id = DeclarationIdentityBinding.PhysicalOnlyId(owner.View.Name, name);
                var parameters = plan.Inputs.Types.Select((type, i) => new BirParameter {
                    Name = "$input" + i, Type = type, Binding = new BirLocalBinding(),
                }).ToArray();
                plan.Inputs.Substitute?.Invoke(parameters.Select(p => (IBirExpression)new BirLocal { Binding = p.Binding }).ToArray());
                var function = new BirFunctionDeclaration {
                    Name = name, DeclarationId = id, Static = true, Vis = "private", Generated = true,
                    Ret = plan.Storage, TypeParams = Array.Empty<BirTypeParameter>(),
                    Params = parameters,
                    Body = new IBirStatement[] { new BirReturn { Value = OptionalField<IBirExpression>.Of(plan.Value) } },
                };
                methods.Add(function);
                owner.Methods.Add(new(new NullableRepresentationViews.Method(function), new(), plan.Demand));
                plan.Replace(OptionalField<IBirExpression>.Of(new BirCallStatic {
                    Target = BirStaticTarget.Kotlin(id, owner: application), Method = name,
                    LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(function),
                    Sig = plan.Inputs.Types, Args = plan.Inputs.Arguments,
                    DynRet = plan.Storage, Sty = plan.Storage,
                }));
            }
            owner.View.Methods = methods.ToArray();
        }
    }
}
