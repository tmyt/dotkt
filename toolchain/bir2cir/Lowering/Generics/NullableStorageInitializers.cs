using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// A private storage initializer only needs to transport its result to the
// selected FieldDef. Keep the store (including initonly) and its control
// flow in the constructor. Only a closed, receiverless value may move.
static class NullableStorageInitializers
{
    internal sealed record Plan(BirGraphValue Owner, IBirExpression Value, Action<OptionalField<IBirExpression>> Replace,
        TypeNode Storage, BirParameter[] Inputs)
    {
        internal NullableRepresentationDemand.Variables Demand { get; } = new();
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
                    Value(field.Init.OrDefault(), replacement => field.Init = replacement, storage[slot], []);
            foreach (var constructor in owner.Constructors)
                foreach (var statement in constructor.PreStmts.OrEmpty().Concat(constructor.Body.OrEmpty()))
                    Stores((BirGraphValue)statement, constructor.Params.OrEmpty());

            void Stores(BirGraphValue node, BirParameter[] parameters)
            {
                if (node is IBirExecutablePayload or BirLocalFunction or BirInlineLambda or BirNewSuspendLambda) return;
                if (node.LocalFieldDefinition is { } slot && selected.Contains(slot))
                {
                    switch (node)
                    {
                        case BirSetField { Recv.Value: BirThis } store:
                            Value(store.Value.OrDefault(), replacement => store.Value = replacement, storage[slot], parameters);
                            return;
                        case BirFieldSetExpression { Recv.Value: BirThis } store:
                            Value(store.Value.OrDefault(), replacement => store.Value = replacement, storage[slot], parameters);
                            return;
                    }
                }
                node.VisitOwnChildSlots((_, role, child) => {
                    if (!NullableRepresentationViews.Frozen(role)) Stores(child.Value, parameters);
                });
            }

            void Value(IBirExpression value, Action<OptionalField<IBirExpression>> replace, TypeNode physical, BirParameter[] parameters)
            {
                // Keep each branch and value-block prefix at its original
                // evaluation point, even when the producer itself can move.
                switch (value)
                {
                    case null:
                        return;
                    case BirConditional branch:
                        Value(branch.Then.OrDefault(), v => branch.Then = v, physical, parameters);
                        Value(branch.Else.OrDefault(), v => branch.Else = v, physical, parameters);
                        return;
                    case BirValueBlock block:
                        Value(block.Result.OrDefault(), v => block.Result = v, physical, parameters);
                        return;
                }
                var expression = (BirGraphValue)value;
                if (Inputs(expression, parameters) is { } inputs)
                    plans.Add(expression, new(owner.Node, value, replace, physical, inputs));
            }
        }
        return plans;
    }

    static BirParameter[] Inputs(BirGraphValue expression, BirParameter[] parameters)
    {
        // Snapshot only immutable constructor arguments: copying a fresh
        // local or a ref would decouple the initializer from its storage.
        var reads = new HashSet<BirLocalBinding>();
        bool closed = true;
        Walk(expression);
        if (!closed) return null;
        var inputs = parameters.Where(parameter => parameter.Binding.HasValue && reads.Contains(parameter.Binding.Value)).ToArray();
        return inputs.Length == reads.Count && inputs.All(p => p.Type.HasValue && SignatureValueTypes.Of(p.Type.Value) is not TypeNode.ByRef)
            ? inputs : null;

        void Walk(BirGraphValue node)
        {
            if (!closed) return;
            if (node is BirThis or IBirStatement or IBirExecutablePayload or BirReturnExpression or BirCallLocal
                or BirLocalFunctionReference or BirBindingReference or BirByRefOf or BirInlineLambda or BirNewSuspendLambda
                or BirLocal { Binding.HasValue: false }
                or BirStackAllocation or BirStackGet or BirStackSet or BirStackAsSpan)
            {
                closed = false;
                return;
            }
            node.VisitLocalBindings((role, binding) => {
                if (node is BirLocal && role == BirLocalBindingRole.Use) reads.Add(binding);
                else closed = false;
            });
            node.VisitOwnChildSlots((_, role, child) => {
                if (!NullableRepresentationViews.Frozen(role)) Walk(child.Value);
            });
        }
    }

    internal static void Materialize(IReadOnlyList<NullableRepresentationDemand.SourceOwnerDemand> demands,
        IReadOnlyDictionary<BirGraphValue, Plan> initializers, InnerApplicationOrder order)
    {
        var plansByOwner = initializers.Values.Where(plan => plan.Demand.OwnerNullableOnly && plan.Demand.Type.Count != 0)
            .ToLookup(plan => plan.Owner, ReferenceEqualityComparer.Instance);
        foreach (var owner in demands)
        {
            if (!plansByOwner.Contains(owner.Declaration)) continue;
            var plans = plansByOwner[owner.Declaration];
            var frame = owner.Frame;
            if (!plans.Any(plan => plan.Demand.Type.Except(frame.NullableIndices).Any())) continue;
            var methods = owner.View.Methods.OrEmpty().ToList();
            var names = methods.Select(method => method.Name.OrDefault()).ToHashSet(StringComparer.Ordinal);
            var application = new TypeNode.Fqn(owner.View.Name, Enumerable.Range(0, frame.SourceArity)
                .Select(index => (TypeNode)new TypeNode.Tv("type", index)).ToArray());
            application = application with { Args = order.SemanticArguments(application) };
            var suffix = 0;
            foreach (var plan in plans)
            {
                if (!plan.Demand.Type.Except(frame.NullableIndices).Any()) continue;
                string name;
                do { name = "$storageInitializer$" + suffix++; } while (!names.Add(name));
                var id = DeclarationIdentityBinding.PhysicalOnlyId(owner.View.Name, name);
                var variables = plan.Inputs.ToDictionary(parameter => parameter.Binding.Value, _ => new BirLocalBinding());
                ((BirGraphValue)plan.Value).Visit(node =>
                    node.RewriteLocalBindingsInPlace((_, binding) => variables.GetValueOrDefault(binding, binding)));
                var function = new BirFunctionDeclaration {
                    Name = name, DeclarationId = id, Static = true, Vis = "private", Generated = true,
                    Ret = plan.Storage, TypeParams = Array.Empty<BirTypeParameter>(),
                    Params = plan.Inputs.Select(parameter => new BirParameter {
                        Name = parameter.Name, Type = parameter.Type, Binding = variables[parameter.Binding.Value],
                    }).ToArray(),
                    Body = new IBirStatement[] { new BirReturn { Value = OptionalField<IBirExpression>.Of(plan.Value) } },
                };
                methods.Add(function);
                owner.Methods.Add(new(new NullableRepresentationViews.Method(function), new(), plan.Demand));
                plan.Replace(OptionalField<IBirExpression>.Of(new BirCallStatic {
                    Target = BirStaticTarget.Kotlin(id, owner: application), Method = name,
                    LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(function),
                    Sig = plan.Inputs.Select(parameter => parameter.Type.Value).ToArray(),
                    Args = plan.Inputs.Select(parameter => (IBirExpression)new BirLocal { Binding = parameter.Binding }).ToArray(),
                    DynRet = plan.Storage, Sty = plan.Storage,
                }));
            }
            owner.View.Methods = methods.ToArray();
        }
    }
}
