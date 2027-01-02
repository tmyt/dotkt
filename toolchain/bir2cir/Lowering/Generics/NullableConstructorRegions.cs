using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Only post-delegation .ctor regions with a closed control-flow and local
// binding boundary can become private callable bodies. A field write, an
// address-sensitive operation or an untransportable use stays in the .ctor.
static class NullableConstructorRegions
{
    internal sealed record Input(BirLocalBinding Binding, TypeNode Type, OptionalField<string> Name,
        OptionalField<TypeNode> KotlinType, OptionalField<TypeNode> NullableGeneric, bool Borrowed = false);

    internal sealed record Plan(int First, IBirStatement[] Statements, Input[] Inputs, bool Receiver)
    {
        internal int End => First + Statements.Length;
        internal NullableRepresentationDemand.Variables Demand { get; } = new();
    }

    sealed class Facts
    {
        internal readonly HashSet<BirLocalBinding> Definitions = [];
        internal readonly HashSet<BirLocalBinding> Uses = [];
        internal readonly HashSet<BirLocalBinding> LocationUses = [];
        internal readonly HashSet<BirLocalBinding> OtherUses = [];
        internal readonly HashSet<int> LabelDefinitions = [];
        internal readonly HashSet<int> LabelTargets = [];
        internal bool Receiver;
        internal bool Address;
        internal bool Barrier;
    }

    internal static IReadOnlyDictionary<BirConstructor, Plan[]> Collect(IReadOnlyList<BirFileDeclaration> roots,
        ValueTypeOracle isValue, ReferenceMetadataIndex references, NullableWitnessDemand witnesses = null)
    {
        var selected = new Dictionary<BirConstructor, Plan[]>(ReferenceEqualityComparer.Instance);
        var generated = new Lazy<NullableWitnessDemand.TypedFrameDemands>(() => witnesses?.AnalyzeGeneratedFrames(roots));
        foreach (var owner in NullableRepresentationViews.Owners(roots))
        {
            var arity = owner.Parameters.OrEmpty().Length;
            if (owner.Node is not BirClassDefinition declaration || arity == 0) continue;
            var referenceReceiver = !isValue(new TypeNode.Fqn(owner.Name) { LocalDefinition = true });
            TypeNode[] ownerArguments = null;
            foreach (var ctor in owner.Constructors)
            {
                if (!ctor.DeclarationId.HasValue || !ctor.Body.HasValue) continue;
                var plans = Regions(ctor, referenceReceiver, references, UsesCapturedWitness);
                if (plans.Length != 0) selected.Add(ctor, plans);
            }

            bool UsesCapturedWitness(IBirStatement[] statements)
            {
                if (!declaration.Generated.OrDefault() || generated.Value is not { } captured
                    || !captured.Types.TryGetValue(owner.Name, out var indices) || indices.Length == 0) return false;
                // The generated owner's witness lives in its type frame. An
                // outlined helper rebinds that frame and cannot use this evidence.
                ownerArguments ??= Enumerable.Range(0, arity).Select(i => (TypeNode)new TypeNode.Tv("type", i)).ToArray();
                return witnesses.MaterializedFrameIndices(new BirBlock { Body = statements }, ownerArguments, captured)
                    .Any(indices.Contains);
            }
        }
        return selected;
    }

    static Plan[] Regions(BirConstructor ctor, bool referenceReceiver, ReferenceMetadataIndex references,
        Func<IBirStatement[], bool> usesCapturedWitness)
    {
        var body = ctor.Body.Value;
        var facts = body.Select(statement => Read((BirGraphValue)statement)).ToArray();
        var outside = new Facts();
        ctor.VisitOwnChildSlots((field, role, child) => {
            if (field != "body" && !NullableRepresentationViews.Frozen(role)) Read(child.Value, outside);
        });
        var addresses = outside.Address || facts.Any(fact => fact.Address);
        var parameters = ctor.Params.OrEmpty().Where(parameter => parameter.Binding.HasValue)
            .ToDictionary(parameter => parameter.Binding.Value);
        var locals = body.Select((statement, index) => (statement, index))
            .Where(part => part.statement is BirVariable { Binding.HasValue: true })
            .Select(part => (Local: (BirVariable)part.statement, part.index)).ToArray();
        var plans = new List<Plan>();
        var start = 0;
        for (var i = 0; i <= body.Length; i++)
        {
            if (i < body.Length && !facts[i].Barrier && (referenceReceiver || !facts[i].Receiver)) continue;
            if (i > start && body.Skip(start).Take(i - start).Any(statement => statement is not BirSourcePoint))
                Consider(start, i);
            start = i + 1;
        }
        return plans.ToArray();

        void Consider(int first, int end)
        {
            var part = facts[first..end];
            var definitions = part.SelectMany(fact => fact.Definitions).ToHashSet();
            var labels = part.SelectMany(fact => fact.LabelDefinitions).ToHashSet();
            if (!labels.IsSupersetOf(part.SelectMany(fact => fact.LabelTargets))) return;
            if (Escapes(outside) || facts.Take(first).Concat(facts.Skip(end)).Any(Escapes)) return;
            var external = part.SelectMany(fact => fact.Uses).Where(binding => !definitions.Contains(binding)).ToHashSet();
            var inputs = new List<Input>();
            foreach (var parameter in parameters.Values)
            {
                if (!external.Remove(parameter.Binding.Value)) continue;
                if (addresses || part.Any(fact => fact.LocationUses.Contains(parameter.Binding.Value))
                    || !Transportable(parameter.Type.OrDefault(), references)) return;
                inputs.Add(new(parameter.Binding.Value, parameter.Type.Value, parameter.Name,
                    parameter.KotlinType, parameter.NullableGeneric));
            }
            foreach (var (local, index) in locals)
            {
                if (index >= first || !external.Remove(local.Binding.Value)) continue;
                if (!Transportable(local.Type.OrDefault(), references)
                    || FBoundStarProjectionErasure.ContainsExistentialProjection(local.Type.Value)
                    || part.Any(fact => fact.OtherUses.Contains(local.Binding.Value))) return;
                // Borrow the original selected location. Reading its value
                // now would move an observable load ahead of the region. A
                // projected value slot need not preserve its shape under ByRef.
                inputs.Add(new(local.Binding.Value, local.Type.Value, local.Name, default, default, Borrowed: true));
            }
            if (external.Count != 0) return;
            var statements = body[first..end];
            if (usesCapturedWitness(statements)) return;
            plans.Add(new(first, statements, inputs.ToArray(), part.Any(fact => fact.Receiver)));

            bool Escapes(Facts fact) => fact.Uses.Overlaps(definitions) || fact.LabelTargets.Overlaps(labels);
        }
    }

    static bool Transportable(TypeNode type, ReferenceMetadataIndex references)
    {
        if (type == null || SignatureValueTypes.IsVoid(type)) return false;
        var closed = true;
        BirGraphNameFields.VisitTypeNodes(type, node => closed &= node is not (TypeNode.Tv or TypeNode.ByRef or TypeNode.Ptr or TypeNode.FnPtr));
        return closed && (references == null
            || FieldLegality.Classify(type, references.IsByRefLikeFqn, out _) == FieldRejection.None);
    }

    static Facts Read(BirGraphValue root, Facts facts = null)
    {
        facts ??= new();
        Visit(root, false);
        return facts;

        void Visit(BirGraphValue node, bool receiver)
        {
            if (node is IBirExecutablePayload) return;
            node.VisitLocalBindings((role, binding) => {
                if (role == BirLocalBindingRole.Binder) facts.Definitions.Add(binding);
                else
                {
                    facts.Uses.Add(binding);
                    if (receiver || node is BirSetLocal) facts.LocationUses.Add(binding);
                    if (node is not (BirLocal or BirSetLocal)) facts.OtherUses.Add(binding);
                }
            });
            // Explicit label IDs are scoped to this executable frame. A
            // candidate can carry them unchanged only if both endpoints move.
            switch (node)
            {
                case BirLabel label: facts.LabelDefinitions.Add(label.Id.Value); break;
                case BirGoto jump: facts.LabelTargets.Add(jump.Id.Value); break;
                case BirBranchIf jump: facts.LabelTargets.Add(jump.Id.Value); break;
            }
            // Keep stores, exits whose target this cut does not own, and
            // deferred callables in the constructor.
            if (node is BirSetField or BirFieldSetExpression or BirStaticFieldSet
                or BirReturn or BirReturnExpression or BirBreak or BirContinue
                or BirFunctionDeclaration or IBirTypeDeclaration or BirLocalFunction or BirLocalFunctionReference
                or BirCallLocal or BirInlineLambda or BirNewSuspendLambda or BirNewClosure or BirNewSam)
                facts.Barrier = true;
            if (node is BirThis) facts.Receiver = true;
            if (node is BirByRefOf or BirByRefLoad or BirByRefStore or BirStackAllocation or BirStackGet or BirStackSet or BirStackAsSpan
                || node is BirCallBinding binding && binding.Kind.OrDefault() == "address"
                || ErasedElementValues.SourceAddressParameters(node)?.Any(type => SignatureValueTypes.Of(type) is TypeNode.ByRef) == true)
                facts.Address = facts.Barrier = true;
            node.VisitOwnTypeFields((_, type) => {
                if (SignatureValueTypes.Of(type) is TypeNode.ByRef or TypeNode.Ptr or TypeNode.FnPtr)
                    facts.Address = facts.Barrier = true;
            });
            node.VisitOwnChildSlots((field, role, child) => {
                if (!NullableRepresentationViews.Frozen(role))
                    Visit(child.Value, receiver || field == "recv");
            });
        }
    }

    internal static void Materialize(IReadOnlyList<NullableRepresentationDemand.SourceOwnerDemand> owners,
        IReadOnlyDictionary<BirConstructor, Plan[]> plans, InnerApplicationOrder order)
    {
        foreach (var owner in owners)
        {
            if (!owner.View.Constructors.Any(plans.ContainsKey)) continue;
            var frame = owner.Frame;
            var application = new TypeNode.Fqn(owner.View.Name, Enumerable.Range(0, frame.SourceArity)
                .Select(index => (TypeNode)new TypeNode.Tv("type", index)).ToArray());
            application = application with { Args = order.SemanticArguments(application) };
            var methods = owner.View.Methods.OrEmpty().ToList();
            var names = methods.Select(method => method.Name.OrDefault()).ToHashSet(StringComparer.Ordinal);
            var suffix = 0;
            foreach (var ctor in owner.View.Constructors)
            {
                if (!plans.TryGetValue(ctor, out var regions)) continue;
                var selected = regions.Where(plan => plan.Demand.CanOutline && plan.Demand.Missing("type", frame).Any()).ToArray();
                if (selected.Length == 0) continue;
                var body = ctor.Body.Value;
                var replaced = new List<IBirStatement>();
                var next = 0;
                foreach (var region in selected)
                {
                    replaced.AddRange(body[next..region.First]);
                    next = region.End;
                    string name;
                    do { name = "$constructorRegion$" + suffix++; } while (!names.Add(name));
                    var id = DeclarationIdentityBinding.PhysicalOnlyId(ctor.DeclarationId.Value, name);
                    var inputs = region.Inputs.Select(input => new BirParameter {
                        Name = input.Name, Binding = new BirLocalBinding(),
                        Type = input.Borrowed ? new TypeNode.ByRef(input.Type) : input.Type,
                        KotlinType = input.KotlinType, NullableGeneric = input.NullableGeneric,
                    }).ToArray();
                    var captures = region.Inputs.Select((input, i) => (Input: input, Parameter: inputs[i]))
                        .ToDictionary(pair => pair.Input.Binding);
                    var statements = region.Statements.Select(statement => (IBirStatement)Rewrite((BirGraphValue)statement)).ToArray();
                    var voidType = new TypeNode.Fqn("void");
                    var entry = new BirFunctionDeclaration {
                        Name = name, DeclarationId = id, Static = !region.Receiver, Vis = "private", Generated = true,
                        Ret = voidType, TypeParams = Array.Empty<BirTypeParameter>(), Params = inputs,
                        Body = statements,
                    };
                    methods.Add(entry);
                    owner.Methods.Add(new(new NullableRepresentationViews.Method(entry), new(), region.Demand));
                    var signature = inputs.Select(input => input.Type.Value).ToArray();
                    // The exact selected signature takes the address of a
                    // borrowed lvalue, just as for a local-function capture.
                    var arguments = region.Inputs.Select(input => (IBirExpression)new BirLocal {
                        Binding = input.Binding, Sty = input.Type,
                    }).ToArray();
                    var definition = RuntimeMethodDefinitions.IdentityOf(entry);
                    IBirExpression call = region.Receiver
                        ? new SelectedKotlinInstance(application, id, name).Call(new BirThis(), signature, arguments,
                            voidType, virtualDispatch: false) with { LocalMethodDefinition = definition, DynRet = voidType }
                        : new BirCallStatic {
                            Target = BirStaticTarget.Kotlin(id, owner: application), Method = name,
                            LocalMethodDefinition = definition, Sig = signature, Args = arguments, DynRet = voidType,
                        };
                    // Debug boundaries do not choose the region. Reopen its
                    // existing lexical ranges in the helper, and preserve
                    // ranges that remain live across the call in the .ctor.
                    var prefix = ctor.PreStmts.OrEmpty();
                    var (_, helper) = SourceScopeBinding.Outline([.. prefix, .. body[..region.First]], call, statements);
                    var (_, endRanges) = SourceScopeBinding.Outline([.. prefix, .. body[..region.End]], call, []);
                    var before = helper.Take(helper.Length - statements.Length).Select(ScopeId).ToArray();
                    var after = endRanges.Select(ScopeId).ToArray();
                    var shared = before.Zip(after).TakeWhile(pair => pair.First == pair.Second).Count();
                    entry.Body = OptionalField<IBirStatement[]>.Of([
                        .. helper, .. after.Reverse().Select(scope => SourceScopeBinding.Boundary(scope, false)),
                    ]);
                    replaced.Add(new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of(call) });
                    replaced.AddRange(before.Skip(shared).Reverse().Select(scope => SourceScopeBinding.Boundary(scope, false)));
                    replaced.AddRange(endRanges.Skip(shared));

                    BirGraphValue Rewrite(BirGraphValue node)
                    {
                        if (node is IBirExecutablePayload) return node;
                        if (node is BirLocal { Binding.HasValue: true } local
                            && captures.TryGetValue(local.Binding.Value, out var read))
                        {
                            if (read.Input.Borrowed)
                                return new BirByRefLoad { Ptr = new BirLocal { Binding = read.Parameter.Binding }, Elem = read.Input.Type };
                            local.Binding = read.Parameter.Binding;
                            return local;
                        }
                        node.VisitOwnChildSlots((_, role, slot) => {
                            if (!NullableRepresentationViews.Frozen(role)) slot.Replace(Rewrite(slot.Value));
                        });
                        if (node is BirSetLocal { Binding.HasValue: true } store
                            && captures.TryGetValue(store.Binding.Value, out var write) && write.Input.Borrowed)
                            return new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of(new BirByRefStore {
                                Ptr = new BirLocal { Binding = write.Parameter.Binding }, Elem = write.Input.Type, Value = store.Value,
                            }) };
                        node.RewriteLocalBindingsInPlace((role, binding) => role == BirLocalBindingRole.Use
                            && captures.TryGetValue(binding, out var value) && !value.Input.Borrowed
                                ? value.Parameter.Binding.Value : binding);
                        return node;
                    }
                }
                replaced.AddRange(body[next..]);
                ctor.Body = replaced.ToArray();
            }
            if (suffix != 0) owner.View.Methods = methods.ToArray();
        }

        static string ScopeId(IBirStatement point) => ((BirSourcePoint)point).Scope.Value.Id.Value;
    }
}
