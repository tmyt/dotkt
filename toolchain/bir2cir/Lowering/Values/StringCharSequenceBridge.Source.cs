using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class StringCharSequenceBridge
{
    internal sealed record SourceBridgeResult(IReadOnlyList<BirClassDefinition> AppendedTypes,
        IReadOnlyList<ClosureSynthesis.MaterializedOccurrence> DelegateAdapters);

    // A Kotlin CharSequence witness can be either a CLR string or an implementer of
    // the Kotlin interface. Neither is a valid CLR constraint on their union.
    internal static BirFileDeclaration ProjectGenericBounds(BirFileDeclaration file) =>
        (BirFileDeclaration)SourceConstraintErasure.Apply(file, ProjectBounds, includeEmptyBounds: false);

    static (TypeNode[] Retained, bool Changed) ProjectBounds(TypeNode[] bounds)
    {
        var physical = bounds.Where(bound => !IsGenericCharSequenceBound(bound)).ToArray();
        return (physical, physical.Length != bounds.Length);
    }

    internal static bool IsGenericCharSequenceBound(TypeNode bound) => bound switch {
        TypeNode.Fqn named => TypedCharSequenceIdentity.IsKotlinCharSequence(named)
            || TypedCharSequenceIdentity.IsPhysicalCharSequence(named),
        TypeNode.Nullable optional => IsGenericCharSequenceBound(optional.Of),
        _ => false,
    };

    internal static IReadOnlyList<BirClassDefinition> ApplyMaterializedReturns(
        BirFileDeclaration file, BirFunctionDeclaration method, ReferenceMetadataIndex refs)
    {
        if (!IsCharSeqT(method.Ret.OrDefault()) || !method.Body.HasValue)
            return Array.Empty<BirClassDefinition>();
        _fired = false;
        var position = file.Pos.OrDefault();
        var context = new ClosureSynthesis.CaptureContext("<file>", position?.F.OrDefault(),
            position?.L.HasValue == true ? position.L.Value : null);
        WalkSourceBridge(new BirGraphSlot(() => method,
            _ => throw new InvalidOperationException("Return adaptation cannot replace its method")),
            new SourceBridgeEnv(context, refs), new(), returnsOnly: true);
        MaterializedExecutable.NormalizeSource(method);
        return _fired ? EmitSourceAdapter(file, refs) : Array.Empty<BirClassDefinition>();
    }

    internal static IReadOnlyList<BirClassDefinition> EmitPendingAdapter(BirFileDeclaration file, ReferenceMetadataIndex refs) =>
        _fired && _physicalWrapDefinition == null ? EmitSourceAdapter(file, refs) : Array.Empty<BirClassDefinition>();

    static IReadOnlyList<BirClassDefinition> EmitSourceAdapter(BirFileDeclaration file, ReferenceMetadataIndex refs)
    {
        if (_physicalWrapDefinition != null) return Array.Empty<BirClassDefinition>();
        var adapter = BuildAdapterDeclaration(refs);
        file.Types = file.Types.OrEmpty().Append(adapter).ToArray();
        return new[] { adapter };
    }

    // Only a new expression supplies a reference signature; delegation uses
    // its own declared base edge when there is no selected local constructor.
    internal delegate TypeNode[] ConstructorParameters(TypeNode.Fqn owner, string declaration, TypeNode[] referenceSignature);
    internal static ConstructorParameters ConstructorSlots(IReadOnlyList<BirFileDeclaration> files, ReferenceMetadataIndex refs)
    {
        // Read actual parameter slots after local String collapse; a use-site
        // signature still describes the original Kotlin declaration.
        var local = new Dictionary<(string, string), TypeNode[]>();
        var innerOrder = new InnerApplicationOrder(files, refs);
        foreach (var file in files)
            foreach (var type in file.Types.OrEmpty())
                foreach (var ctor in type.Ctors.OrEmpty())
                    if (ctor.DeclarationId.OrDefault() is string id && ctor.Params.OrDefault() is { } parameters
                        && parameters.Any(p => PotentialView(p.Type.OrDefault())))
                        local[(type.Name.Value, id)] = parameters.Select(p => p.Type.OrDefault()).ToArray();
        var referenced = new Dictionary<(string Name, int Arity, string ClrScope, string KotlinScope, string Id),
            (TypeNode.Fqn Owner, TypeNode[] Slots)?>();
        return (owner, id, referenceSignature) => {
            if (owner == null || id == null) return null;
            if (owner.DeclarationAssembly == null && local.TryGetValue((owner.Name, id), out var slots))
                return innerOrder.DeclarationArguments(owner) is { Length: > 0 } args
                    ? slots.Select(slot => SubstCallTvs(slot, args, Array.Empty<TypeNode>())).ToArray() : slots;
            // A stripped reference exports an exact constructor identity. Do not
            // use another overload's parameter types or reflect unrelated calls.
            if (referenceSignature?.Any(t => IsCharSeqT(t) || IsSourceCharSeqT(t)) != true) return null;
            var key = (owner.Name, owner.Args?.Length ?? 0, owner.Assembly, owner.KotlinAssembly, id);
            if (!referenced.TryGetValue(key, out var open))
                referenced[key] = open = refs?.ReferencedKotlinConstructorSlots(owner, id);
            if (open is not { } selected) return null;
            var ownerArgs = innerOrder.DeclarationArguments(selected.Owner with { Args = owner.Args }) ?? Array.Empty<TypeNode>();
            return selected.Slots.Select(t => PreserveReferenceNull(SubstCallTvs(t, ownerArgs, Array.Empty<TypeNode>()))).ToArray();
        };
        static TypeNode PreserveReferenceNull(TypeNode slot) => slot is TypeNode.Fqn && (IsScalarCharSequence(slot) || IsSourceCharSeqT(slot))
            ? new TypeNode.Nullable(slot) : slot;
        static bool PotentialView(TypeNode type) => type switch {
            TypeNode.Tv { Scope: "type" } => true,
            TypeNode.Nullable nullable => PotentialView(nullable.Of),
            TypeNode.Oblivious platform => PotentialView(platform.Of),
            TypeNode.Array array => PotentialView(array.Elem),
            _ => IsScalarCharSequence(type) || IsStringTokT(type),
        };
    }

    // This entry owns the continuing source graph. Newly authored callback
    // ingredients are returned by their actual slots, not detached snapshots.
    internal static SourceBridgeResult Apply(BirFileDeclaration file, ReferenceMetadataIndex refs, ConstructorParameters constructorSlots,
        CharSeqStringLowering.CharSeqRetLambdas retLambdas, CharSeqStringLowering.MemberSlots results = null)
    {
        _retLambdas = retLambdas;
        _fired = false;
        if (retLambdas != null) SourceRetypeLiftedRets(file, retLambdas, refs);
        var materialized = new List<ClosureSynthesis.MaterializedOccurrence>();
        var position = file.Pos.OrDefault();
        var context = new ClosureSynthesis.CaptureContext("<file>", position?.F.OrDefault(),
            position?.L.HasValue == true ? position.L.Value : null);
        WalkSourceBridge(new BirGraphSlot(() => file, _ => throw new InvalidOperationException("A bridge cannot replace its file")),
            new SourceBridgeEnv(context, refs, constructorSlots), materialized, results: results);
        IReadOnlyList<BirClassDefinition> appended = Array.Empty<BirClassDefinition>();
        if (_physicalWrapDefinition == null && (_fired || SourceUsesCharSequenceView(file))) appended = EmitSourceAdapter(file, refs);
        return new SourceBridgeResult(appended, materialized);
    }

    sealed class SourceBridgeEnv
    {
        internal IReadOnlyDictionary<string, TypeNode> Vars { get; }
        internal TypeNode RetType { get; }
        internal (TypeNode.Fqn Self, TypeNode.Fqn Base) Owner { get; }
        internal ClosureSynthesis.CaptureContext Context { get; }
        internal ReferenceMetadataIndex References { get; }
        internal ConstructorParameters ConstructorSlots { get; }
        internal SourceBridgeEnv(ClosureSynthesis.CaptureContext context, ReferenceMetadataIndex refs,
            ConstructorParameters constructorSlots = null)
            : this(new Dictionary<string, TypeNode>(StringComparer.Ordinal), null, default, context, refs, constructorSlots) { }
        SourceBridgeEnv(IReadOnlyDictionary<string, TypeNode> vars, TypeNode ret,
            (TypeNode.Fqn, TypeNode.Fqn) owner, ClosureSynthesis.CaptureContext context,
            ReferenceMetadataIndex refs, ConstructorParameters constructorSlots)
        { Vars = vars; RetType = ret; Owner = owner; Context = context; References = refs; ConstructorSlots = constructorSlots; }

        internal SourceBridgeEnv WithDecl(BirGraphValue node)
        {
            var context = ClosureSynthesis.ContextFor(node, Context);
            if (node is IBirTypeDeclaration type && type.Kind.OrDefault() is "class" or "interface" or "struct" or "enum")
                return new(Vars, RetType, (new TypeNode.Fqn(type.Name.Value), type.Base.OrDefault() as TypeNode.Fqn), context, References, ConstructorSlots);
            var parametersPresent = node switch {
                BirFunctionDeclaration value => value.Params.HasValue,
                BirConstructor value => value.Params.HasValue,
                BirClosureDefinition value => value.Params.HasValue,
                BirNewSuspendLambda value => value.Params.HasValue,
                BirInlineLambda value => value.Params.HasValue,
                BirInheritedClassMethod value => value.Params.HasValue,
                _ => false,
            };
            if (!parametersPresent) return new(Vars, RetType, Owner, context, References, ConstructorSlots);
            var vars = new Dictionary<string, TypeNode>(Vars, StringComparer.Ordinal);
            node.VisitSourceParameters((name, type) => vars[name] = type);
            var ret = node is BirNewSuspendLambda ? null : SourceBridgeOwnType(node, "ret") ?? RetType;
            return new(vars, ret, Owner, context, References, ConstructorSlots);
        }

        internal SourceBridgeEnv WithVar(string name, TypeNode type)
            => new(new Dictionary<string, TypeNode>(Vars, StringComparer.Ordinal) { [name] = type }, RetType, Owner, Context, References, ConstructorSlots);
    }

    static TypeNode SourceBridgeOwnType(BirGraphValue node, string field)
    {
        TypeNode result = null;
        node.VisitOwnTypeFields((name, type) => { if (name == field) result = type; });
        return result;
    }

    // Report a selected collapsed result to its enclosing evaluation block,
    // whose source stamp otherwise hides the physical result from its caller.
    static bool WalkSourceBridge(BirGraphSlot slot, SourceBridgeEnv env,
        List<ClosureSynthesis.MaterializedOccurrence> materialized, bool returnsOnly = false, CharSeqStringLowering.MemberSlots results = null)
    {
        var node = slot.Value;
        if (node == null || node is IBirExecutablePayload) return false;
        var childEnv = env.WithDecl(node);
        if (results != null) SelectFreshArraySlots(node, env, results);
        var collapsedResult = false;
        node.VisitSourceChildren((field, _, child) => {
            if (results != null && field == "value" && node is BirArraySet store)
                child.Replace((BirGraphValue)CharSeqStringLowering.SelectFreshArray(store.Value.Value,
                    ArrayConstructionLowering.ArrayElementOf(BirGraphStaticType.Surface(store.Array.OrDefault(), env.Vars)), env.Vars));
            WalkSourceBridge(child, childEnv, materialized, returnsOnly, results);
        }, region => {
            // Preserve the original valueBlock-only snapshot: its result sees
            // all declared local types, but a variable's initializer does not
            // see itself. Other regions do not acquire this sibling scope.
            var current = childEnv;
            if (results != null && node is BirForArray loop && loop.Var.HasValue) {
                CharSeqStringLowering.BindArrayElement(loop, childEnv.Vars);
                if (loop.Elem.HasValue) current = current.WithVar(loop.Var.Value, loop.Elem.Value);
            }
            for (var index = 0; index < region.Statements.Length; index++)
            {
                var at = index;
                WalkSourceBridge(new BirGraphSlot(() => (BirGraphValue)region.Statements[at],
                    value => region.Statements[at] = (IBirStatement)value), current, materialized, returnsOnly, results);
                if (region.Statements[index] is BirVariable { Name.HasValue: true, Type.HasValue: true } variable)
                    current = current.WithVar(variable.Name.Value, variable.Type.Value);
            }
            var resultEnv = node is BirValueBlock ? current : childEnv;
            if (region.Result is { } result && WalkSourceBridge(result, resultEnv, materialized, returnsOnly, results)
                && node is BirValueBlock block)
                collapsedResult = CharSeqStringLowering.MemberSlots.BindResultBlock(block);
        });
        if (returnsOnly && node is not (BirReturn or BirReturnExpression)) return false;
        if (results != null) {
            // An existing vector (including one returned through Array<T>)
            // keeps its actual component. Only a fresh allocation can choose
            // the collapsed string component of the tentative local slot.
            if (node is BirVariable { Init.HasValue: true, Type.HasValue: true } variable
                && ArrayConstructionLowering.ArrayElementOf(variable.Type.Value) != null
                && BirGraphStaticType.Surface(variable.Init.Value, env.Vars) is { } actual
                && CharSeqStringLowering.MatchesCollapsedSlot(actual, variable.Type.Value))
                variable.Type = actual;
            var slotType = node switch {
                BirFieldGet or BirStaticFieldGet or BirLateinitGet => results.Field(node),
                BirLocal l when l.Name.HasValue && env.Vars.TryGetValue(l.Name.Value, out var declared) => declared,
                _ => null,
            };
            if (slotType != null)
                node.RewriteOwnTypeFieldsInPlace((name, _, type) => name == "sty" && (CharSeqStringLowering.MatchesCollapsedSlot(type, slotType)
                    || node is BirLocal && CharSeqStringLowering.MatchesCollapsedSlot(slotType, type))
                    ? slotType : type);
            if (node is BirConditional c && c.Type.HasValue) {
                var thenType = BirGraphStaticType.Surface(c.Then.OrDefault(), env.Vars);
                var elseType = BirGraphStaticType.Surface(c.Else.OrDefault(), env.Vars);
                if (thenType is TypeNode.Array && thenType == elseType && CharSeqStringLowering.MatchesCollapsedSlot(c.Type.Value, thenType))
                    CharSeqStringLowering.SelectFreshArray(c, thenType, env.Vars);
            }
            CharSeqStringLowering.BindArrayElement(node, env.Vars);
        }
        if (node is BirCallStatic or BirCallInstance)
            collapsedResult = CharSeqStringLowering.MemberSlots.Bind(results, env.References, node, env.Vars);
        if (node is BirConstructor constructor) SourceWrapDelegationArgs(constructor, childEnv);
        var replacement = SourceBridgeTransform(node, env, materialized);
        if (!ReferenceEquals(replacement, node)) slot.Replace(replacement);
        return collapsedResult;
    }

    static void SelectFreshArraySlots(BirGraphValue node, SourceBridgeEnv env, CharSeqStringLowering.MemberSlots results)
    {
        IBirExpression Select(IBirExpression value, TypeNode target) => CharSeqStringLowering.SelectFreshArray(value, target, env.Vars);
        OptionalField<IBirExpression> Slot(OptionalField<IBirExpression> field, TypeNode target) =>
            field.HasValue ? OptionalField<IBirExpression>.Of(Select(field.Value, target)) : field;
        static bool MayAllocate(IBirExpression value) => value is BirNewArray or BirNewArrayInit or BirNewArraySized
            or BirSpreadConcat or BirConditional or BirValueBlock;
        switch (node)
        {
            case BirVariable v: v.Init = Slot(v.Init, v.Type.OrDefault()); break;
            case BirFieldDeclaration f: f.Init = Slot(f.Init, f.Type.OrDefault()); break;
            case BirSetLocal s when s.Name.HasValue && env.Vars.TryGetValue(s.Name.Value, out var location):
                s.Value = Slot(s.Value, location); break;
            case BirReturn r: r.Value = Slot(r.Value, env.RetType); break;
            case BirReturnExpression r: r.Value = Slot(r.Value, env.RetType); break;
            case BirCast c: c.E = Slot(c.E, c.Type.OrDefault()); break;
            case BirSetField s: s.Value = Slot(s.Value, results.Field(s)); break;
            case BirStaticFieldSet s: s.Value = Slot(s.Value, results.Field(s)); break;
            case BirFieldSetExpression s: s.Value = Slot(s.Value, results.Field(s)); break;
            case BirConstructor c when c.DelegationSig.HasValue:
                var arguments = c.ThisArgs.OrDefault() ?? c.BaseArgs.OrDefault();
                if (arguments == null || !arguments.Any(MayAllocate)) break;
                var owner = c.ThisArgs.HasValue ? env.Owner.Self : env.Owner.Base;
                var targets = env.ConstructorSlots?.Invoke(owner, c.DelegationDeclarationId.OrDefault(), c.DelegationSig.Value) ?? c.DelegationSig.Value;
                for (var i = 0; i < Math.Min(arguments.Length, targets.Length); i++) arguments[i] = Select(arguments[i], targets[i]);
                break;
            case BirNew n when n.Args.OrDefault() is { } actual && actual.Any(MayAllocate):
                var signature = n.ArgTypes.OrDefault();
                var slots = env.ConstructorSlots?.Invoke(n.Type.OrDefault() as TypeNode.Fqn, n.ConstructorDeclarationId.OrDefault(), signature) ?? signature;
                if (slots != null && slots.Length == actual.Length)
                    for (var i = 0; i < actual.Length; i++) actual[i] = Select(actual[i], slots[i]);
                break;
            case BirCallStatic or BirCallInstance when SourceBridgeArguments(node) is { } args && args.Any(MayAllocate):
                var (id, sig) = node is BirCallStatic sc ? (sc.DeclarationId.OrDefault(), sc.Sig.OrDefault() ?? sc.ShapeTypes.OrDefault())
                    : (((BirCallInstance)node).DeclarationId.OrDefault(), ((BirCallInstance)node).Sig.OrDefault() ?? ((BirCallInstance)node).ShapeTypes.OrDefault());
                var parameters = results.Parameters(id, sig, env.References);
                if (sig != null && sig.Length == args.Length)
                    for (var i = 0; i < args.Length; i++)
                        if (MayAllocate(args[i]) && (parameters?.Length == sig.Length ? parameters[i] : sig[i]) is { } slot)
                            args[i] = Select(args[i], SourceSpecializeCallType(slot, node));
                break;
        }
    }

    static BirGraphValue SourceBridgeTransform(BirGraphValue node, SourceBridgeEnv env,
        List<ClosureSynthesis.MaterializedOccurrence> materialized)
    {
        switch (node)
        {
            case BirNewSuspendLambda suspend when suspend.TypeParams.HasValue:
                // An inline default may have materialized a donor frame after the
                // original declarations were projected. These are physical helper slots.
                foreach (var parameter in suspend.TypeParams.Value)
                    if (parameter.Constraints.OrDefault() is { } bounds && ProjectBounds(bounds) is (var retained, true))
                        parameter.Constraints = retained;
                break;
            case BirArraySet set when IsScalarCharSequence(set.Elem.OrDefault()) && set.Value.HasValue:
                set.Value = OptionalField<IBirExpression>.Of(SourceCoerceCharSeqArg(set.Value.Value, env, set.Elem.Value));
                break;
            case BirNewArray array when IsScalarCharSequence(array.Elem.OrDefault()) && array.Elems.HasValue:
                for (var i = 0; i < array.Elems.Value.Length; i++)
                    array.Elems.Value[i] = SourceCoerceCharSeqArg(array.Elems.Value[i], env, array.Elem.Value);
                break;
            case BirCallStatic call:
                SourceWrapCallArgs(call, env, materialized); break;
            case BirCallInstance call:
                if (call.OwnerType.OrDefault() is TypeNode.Fqn owner && TypedCharSequenceIdentity.IsPhysicalCharSequence(owner) && call.Recv.HasValue)
                    call.Recv = OptionalField<IBirExpression>.Of(SourceCoerceCharSeqArg(call.Recv.Value, env, call.OwnerType.Value));
                SourceWrapCallArgs(call, env, materialized); break;
            case BirConditional conditional:
                if (conditional.Type.OrDefault() is TypeNode.Fqn or TypeNode.Nullable { Of: TypeNode.Fqn }
                    && IsScalarCharSequence(conditional.Type.Value))
                    SourceCoerceCharSeqArg(conditional, env, conditional.Type.Value);
                break;
            case BirDelegateInvoke invoke:
                if (invoke.FuncType.OrDefault() is TypeNode.Fn function && invoke.Args.HasValue
                    && invoke.Args.Value.Length == function.DelegateParams.Length)
                    for (var index = 0; index < invoke.Args.Value.Length; index++)
                        if (IsCharSeqT(function.DelegateParams[index]) && invoke.Args.Value[index] is { } argument)
                            invoke.Args.Value[index] = SourceCoerceCharSeqArg(argument, env, function.DelegateParams[index]);
                break;
            case BirNewDelegate or BirNewClosure:
                SourceSyncDelegateFuncRet(node, env.References); break;
            case BirNew construction:
                SourceWrapNewCtorArgs(construction, env); break;
            case BirVariable variable when variable.Type.HasValue && IsCharSeqT(variable.Type.Value) && variable.Init.HasValue:
                variable.Init = OptionalField<IBirExpression>.Of(SourceCoerceCharSeqArg(variable.Init.Value, env, variable.Type.Value));
                break;
            case BirSetLocal store when store.Name.HasValue && store.Value.HasValue
                && env.Vars.TryGetValue(store.Name.Value, out var target) && IsCharSeqT(target):
                store.Value = OptionalField<IBirExpression>.Of(SourceCoerceCharSeqArg(store.Value.Value, env, target));
                break;
            case BirReturn statement when IsCharSeqT(env.RetType) && statement.Value.HasValue:
                statement.Value = OptionalField<IBirExpression>.Of(SourceCoerceCharSeqArg(statement.Value.Value, env, env.RetType));
                break;
            case BirReturnExpression expression when IsCharSeqT(env.RetType) && expression.Value.HasValue:
                expression.Value = OptionalField<IBirExpression>.Of(SourceCoerceCharSeqArg(expression.Value.Value, env, env.RetType));
                break;
            case BirCast cast:
                return SourceWrapCast(cast, env);
        }
        return node;
    }

    static void SourceWrapDelegationArgs(BirConstructor constructor, SourceBridgeEnv env)
    {
        if (!constructor.DelegationSig.HasValue) return;
        var arguments = constructor.ThisArgs.OrDefault() ?? constructor.BaseArgs.OrDefault();
        if (arguments == null) return;
        var owner = constructor.ThisArgs.HasValue ? env.Owner.Self : env.Owner.Base;
        var slots = env.ConstructorSlots?.Invoke(owner, constructor.DelegationDeclarationId.OrDefault(), constructor.DelegationSig.Value);
        // Local delegation uses the selected declaration after String collapse.
        // Otherwise keep the open signature, closing base arguments for super calls.
        var parameters = slots ?? constructor.DelegationSig.Value;
        var ownerArgs = owner?.Args ?? Array.Empty<TypeNode>();
        for (var index = 0; index < Math.Min(arguments.Length, parameters.Length); index++)
        {
            if (arguments[index] is not { } argument) continue;
            var type = slots == null ? SubstCallTvs(parameters[index], ownerArgs, Array.Empty<TypeNode>()) : parameters[index];
            if (IsCharSeqT(type))
                arguments[index] = SourceCoerceCharSeqArg(argument, env, type);
            else if (index < constructor.DelegationSig.Value.Length)
                arguments[index] = SourceCollapsedConstructorArgument(argument, env, constructor.DelegationSig.Value[index], type);
        }
    }

    static IBirExpression[] SourceBridgeArguments(BirGraphValue node) => node switch {
        BirCallStatic value => value.Args.OrDefault(), BirCallInstance value => value.Args.OrDefault(), _ => null,
    };

    static void SourceWrapCallArgs(BirGraphValue call, SourceBridgeEnv env,
        List<ClosureSynthesis.MaterializedOccurrence> materialized)
    {
        var arguments = SourceBridgeArguments(call);
        var signature = call switch {
            BirCallStatic value => value.Sig.OrDefault() ?? value.ShapeTypes.OrDefault(),
            BirCallInstance value => value.Sig.OrDefault() ?? value.ShapeTypes.OrDefault(), _ => null,
        };
        if (arguments == null || signature == null) return;
        for (var index = 0; index < Math.Min(signature.Length, arguments.Length); index++)
        {
            var open = signature[index];
            if (open == null || arguments[index] is not { } argument) continue;
            var target = SourceSpecializeCallType(open, call);
            if (IsCharSeqT(target))
            {
                arguments[index] = SourceCoerceCharSeqArg(argument, env, target);
                continue;
            }
            // Test the open return before specializing, just as the existing
            // call-boundary policy does; no wider generic target inference.
            if (UnwrapFn(open) is not { } openTarget || !IsCharSeqT(openTarget.Ret)
                || SourceSpecializeCallType(openTarget, call) is not TypeNode.Fn targetFunction
                || UnwrapFn(SourceExprType(argument, env)) is not { } source
                || source.Suspend || targetFunction.Suspend || !IsStringTokT(source.Ret)
                || !SameDelegateParams(source, targetFunction)) continue;
            arguments[index] = SourceBuildDelegateReturnAdapter(argument, source, targetFunction);
            var at = index;
            materialized.Add(new(new BirGraphSlot(() => (BirGraphValue)SourceBridgeArguments(call)[at],
                value => SourceBridgeArguments(call)[at] = (IBirExpression)value), env.Context));
        }
    }

    static TypeNode SourceSpecializeCallType(TypeNode type, BirGraphValue call)
    {
        var (owner, methodArgs) = call switch {
            BirCallStatic value => (value.OwnerType.OrDefault() ?? value.Owner.OrDefault(), value.TypeArgs.OrDefault()),
            BirCallInstance value => (value.OwnerType.OrDefault(), value.TypeArgs.OrDefault()),
            _ => ((TypeNode)null, (TypeNode[])null),
        };
        var validMethods = methodArgs != null && methodArgs.All(type => type != null) ? methodArgs : Array.Empty<TypeNode>();
        return SubstCallTvs(type, owner is TypeNode.Fqn { Args: { } arguments } ? arguments : Array.Empty<TypeNode>(), validMethods);
    }

    static TypeNode SourceExprType(IBirExpression expression, SourceBridgeEnv env)
        => expression is BirGraphValue value && value.FunctionTypeStamp is { } function
            ? function : BirGraphStaticType.Surface(expression, env.Vars);

    static BirNewClosure SourceBuildDelegateReturnAdapter(IBirExpression value, TypeNode.Fn source, TypeNode.Fn target)
    {
        _fired = true;
        var name = "dotkt$StringCharSequenceDelegateAdapter$" + System.Threading.Interlocked.Increment(ref _delegateAdapterCounter);
        var variables = new List<TypeNode.Tv>();
        CollectTvs(source, variables); CollectTvs(target, variables);
        var parameters = target.DelegateParams.Select((type, index) => new BirLambdaParameter {
            Name = "p" + index, Type = BirGraphValue.CopyType(type),
        }).ToArray();
        var invoke = new BirDelegateInvoke {
            FuncType = BirGraphValue.CopyType(source),
            Recv = new BirFieldGet { Sty = BirGraphValue.CopyType(source), OwnerType = new TypeNode.Fqn(name),
                Recv = new BirThis(), Name = "source" },
            Args = parameters.Select(parameter => (IBirExpression)new BirLocal { Name = parameter.Name }).ToArray(),
        };
        return new BirNewClosure {
            ClosureType = new TypeNode.Fqn(name), Captures = new[] { value }, Method = "invoke",
            FuncType = BirGraphValue.CopyType(target),
            TypeArgs = variables.Count == 0 ? default : OptionalField<TypeNode[]>.Of(variables.Cast<TypeNode>().ToArray()),
            SynthClass = new BirClosureDefinition {
                Name = name, Fields = new[] { new BirCaptureDescriptor { Name = "source", Type = BirGraphValue.CopyType(source) } },
                Params = parameters, Ret = BirGraphValue.CopyType(target.Ret),
                Body = new IBirStatement[] { new BirReturn { Value = SourceWrapAdapter(invoke) } },
                TypeParams = variables.Count == 0 ? default : OptionalField<BirTypeParameter[]>.Of(
                    variables.Select((_, index) => new BirTypeParameter { Name = "T" + index }).ToArray()),
            },
        };
    }

    // A nonnullable slot or an actual !! assertion permits peeling String?.
    // Nullable slots otherwise keep a conditional adapter/null result, with a
    // single spill for values which cannot be reread. Conditional value arms
    // are converted independently; an existing CharSequence view is unchanged.
    static IBirExpression SourceCoerceCharSeqArg(IBirExpression value, SourceBridgeEnv env, TypeNode target)
    {
        var source = BirGraphStaticType.Surface(value, env.Vars);
        if (CanRestoreMaterializedValue(source, target)
            || IsScalarCharSequence(target) && source is (TypeNode.Tv or TypeNode.Nullable { Of: TypeNode.Tv }))
            return SourceRestoreErasedCharSequence(value, target, env.References);
        var conversion = SelectCharSequenceConversion(source,
            target is TypeNode.Fqn, SourceIsNotNullAssertion(value), value is BirConditional);
        if (AdaptScalarValue(conversion, value, source, env.References) is { } adapted) return adapted;
        if (conversion == CharSequenceConversion.Branches && value is BirConditional conditional)
        {
            if (conditional.Then.HasValue) conditional.Then = OptionalField<IBirExpression>.Of(SourceCoerceCharSeqArg(conditional.Then.Value, env, target));
            if (conditional.Else.HasValue) conditional.Else = OptionalField<IBirExpression>.Of(SourceCoerceCharSeqArg(conditional.Else.Value, env, target));
        }
        return value;
    }

    static bool SourceIsNotNullAssertion(IBirExpression value)
    {
        if (value is not BirValueBlock block || block.Result.OrDefault() is not BirConditional conditional
            || conditional.Else.OrDefault() is not BirThrowExpression
            || conditional.Cond.OrDefault() is not BirUnaryOperation unary || unary.Op.OrDefault() != "!"
            || unary.E.OrDefault() is not BirObjectEquals equal
            || equal.Rhs.OrDefault() is not BirConstant rhs
            || !(rhs.Value.IsNull || rhs.Value.OrDefault() is BirLiteral.NullLiteral)) return false;
        var lhs = (equal.Lhs.OrDefault() as BirLocal)?.Name.OrDefault();
        var then = (conditional.Then.OrDefault() as BirLocal)?.Name.OrDefault();
        return lhs != null && lhs == then;
    }

    static bool SourceIsStaticString(IBirExpression value, SourceBridgeEnv env)
        => IsStringTokT(BirGraphStaticType.Surface(value, env.Vars));

    static void SourceWrapNewCtorArgs(BirNew node, SourceBridgeEnv env)
    {
        if (!node.Args.HasValue) return;
        var signature = node.ArgTypes.OrEmpty();
        var parameters = env.ConstructorSlots?.Invoke(node.Type.OrDefault() as TypeNode.Fqn, node.ConstructorDeclarationId.OrDefault(), signature);
        if (parameters == null || parameters.Length != node.Args.Value.Length) return;
        for (var index = 0; index < parameters.Length; index++)
        {
            if (node.Args.Value[index] is not { } argument) continue;
            var slot = parameters[index];
            if (IsScalarCharSequence(slot) || IsSourceCharSeqT(slot))
                node.Args.Value[index] = SourceCoerceCharSeqArg(argument, env, slot);
            else if (index < signature.Length)
                node.Args.Value[index] = SourceCollapsedConstructorArgument(argument, env, signature[index], slot);
        }
    }

    internal static bool RestoresClosureReturn(string owner, BirFunctionDeclaration method, CharSeqStringLowering.CharSeqRetLambdas returns)
        => returns.Closures.TryGetValue(owner, out var body) && method.Name.OrDefault() == body && IsStringTokT(method.Ret.OrDefault());

    static IBirExpression SourceCollapsedConstructorArgument(IBirExpression value, SourceBridgeEnv env, TypeNode declared, TypeNode slot)
        => (IsScalarCharSequence(declared) || IsSourceCharSeqT(declared))
            && (IsStringTokT(slot) || slot is TypeNode.Nullable n && IsStringTokT(n.Of))
            ? CharSeqStringLowering.SnapshotForStringSlot(value, env.Vars, slot is TypeNode.Nullable
                || declared is TypeNode.Nullable or TypeNode.Oblivious
                || BirGraphStaticType.Surface(value, env.Vars) is TypeNode.Nullable or TypeNode.Oblivious) ?? value : value;

    static void SourceRetypeLiftedRets(BirFileDeclaration file, CharSeqStringLowering.CharSeqRetLambdas returns,
        ReferenceMetadataIndex refs)
    {
        foreach (var method in file.Methods.OrEmpty())
            if (method.DeclarationId.OrDefault() is { } selected && returns.Statics.Contains(selected)
                && IsStringTokT(method.Ret.OrDefault()))
                method.Ret = refs.CharSequenceRepresentation;
        foreach (var type in file.Types.OrEmpty())
            if (type.Name.OrDefault() is { } closureName && returns.Closures.ContainsKey(closureName))
                foreach (var method in type.Methods.OrEmpty())
                    if (RestoresClosureReturn(type.Name.Value, method, returns))
                        method.Ret = refs.CharSequenceRepresentation;
    }

    static void SourceSyncDelegateFuncRet(BirGraphValue node, ReferenceMetadataIndex refs)
    {
        if (_retLambdas == null) return;
        var target = node switch {
            BirNewDelegate value => value.DeclarationId.OrDefault() is { } selected && _retLambdas.Statics.Contains(selected),
            BirNewClosure value => value.ClosureType.OrDefault() is TypeNode.Fqn type && _retLambdas.Closures.ContainsKey(type.Name),
            _ => false,
        };
        if (!target || node.FunctionTypeStamp is not TypeNode.Fn function || !IsStringTokT(function.Ret)) return;
        var converted = function with { Ret = refs.CharSequenceRepresentation };
        if (node is BirNewDelegate literal) literal.FuncType = converted;
        else ((BirNewClosure)node).FuncType = converted;
    }

    static BirGraphValue SourceWrapCast(BirCast cast, SourceBridgeEnv env)
    {
        var restored = cast.FunctionValueRestoration.IsPresent;
        cast.FunctionValueRestoration = default;
        if (!cast.E.HasValue || !IsScalarCharSequence(cast.Type.OrDefault())) return cast;
        if (restored || SourceExprType(cast.E.Value, env) is TypeNode.Fqn { Name: "object" or "System.Object" or "kotlin.Any" })
            return SourceRestoreErasedCharSequence(cast.E.Value, cast.Type.Value, env.References);
        return SourceIsStaticString(cast.E.Value, env) ? SourceWrapAdapter(cast.E.Value) : cast;
    }

    static BirValueBlock SourceRestoreErasedCharSequence(IBirExpression value, TypeNode target, ReferenceMetadataIndex refs)
    {
        var name = "__csrestore$" + System.Threading.Interlocked.Increment(ref _counter);
        BirLocal Read() => new() { Name = name };
        BirCast Cast(TypeNode type) => new() { Type = BirGraphValue.CopyType(type), E = Read() };
        BirConditional Branch(TypeNode type, IBirExpression converted, IBirExpression otherwise) => new() {
            Type = BirGraphValue.CopyType(target), Cond = new BirIsInstance { Type = BirGraphValue.CopyType(type), E = Read() },
            Then = OptionalField<IBirExpression>.Of(converted), Else = OptionalField<IBirExpression>.Of(otherwise),
        };
        var unchanged = new BirCast { Type = BirGraphValue.CopyType(target), E = Read() };
        var builderType = ClrMemberResolution.CoreOwner(refs, "System.Text.StringBuilder");
        var builder = Branch(builderType, SourceWrapAdapter(ClrMemberResolution.Authored(refs, new BirNativeInstance {
            Type = builderType, Method = "ToString", Ret = new TypeNode.Fqn("System.String"),
            Recv = Cast(builderType), Args = Array.Empty<IBirExpression>(), ArgTypes = Array.Empty<TypeNode>(),
        })), unchanged);
        var stringType = new TypeNode.Fqn("kotlin.String");
        return new BirValueBlock {
            Stmts = new IBirStatement[] { new BirVariable { Name = name, Type = new TypeNode.Fqn("object"), Init = OptionalField<IBirExpression>.Of(value) } },
            Result = Branch(stringType, SourceWrapAdapter(Cast(stringType)), builder),
        };
    }

    static BirNew SourceWrapAdapter(IBirExpression value)
    {
        _fired = true;
        return SourceAdapterConstruction(value);
    }

    static BirNew SourceAdapterConstruction(IBirExpression value) => new() {
        Type = new TypeNode.Fqn(Adapter), LocalCtorIndex = 0,
        ArgTypes = new TypeNode[] { new TypeNode.Fqn("kotlin.String") }, Args = new[] { value },
    };

    static CharSequenceConversion SlotReturnConversion(TypeNode source, TypeNode target) =>
        IsScalarCharSequence(target)
            ? SelectCharSequenceConversion(source,
                nonNullSlot: false, notNullAssertion: false, conditional: false)
            : CharSequenceConversion.None;

    internal static bool CanAdaptSlotReturn(TypeNode source, TypeNode target) =>
        SlotReturnConversion(source, target) != CharSequenceConversion.None;

    internal static IBirExpression TryAdaptSlotReturn(IBirExpression value, TypeNode source, TypeNode target,
        ReferenceMetadataIndex refs) => AdaptScalarValue(SlotReturnConversion(source, target), value, source, refs);

    // Late physical forwarders cannot introduce an unbound source constructor.
    // Their adapter belongs to this assembly and was bound with its classifier.
    const string PhysicalWrap = "FromNativeText";
    internal static IBirExpression AdaptPhysicalSlotReturn(IBirExpression value, TypeNode source, TypeNode target) =>
        CanAdaptSlotReturn(source, target) ? PhysicalView(value, target) : null;

    internal static IBirExpression RestorePhysicalValue(IBirExpression value, TypeNode source, TypeNode target) =>
        CanRestoreMaterializedValue(source, target) ? PhysicalView(value, target) : null;

    static BirCallStatic PhysicalView(IBirExpression value, TypeNode target) =>
        new() {
            Target = BirStaticTarget.Lowered(new TypeNode.Fqn(Adapter)), Method = PhysicalWrap,
            LocalMethodDefinition = _physicalWrapDefinition ?? throw new InvalidOperationException("Missing emitted CharSequence adapter"),
            Sig = new TypeNode[] { new TypeNode.Fqn("System.Object") },
            Ret = target is TypeNode.Nullable nullable ? nullable.Of : target is TypeNode.Oblivious platform ? platform.Of : target,
            Args = new[] { value }
        };

    static IBirExpression AdaptScalarValue(CharSequenceConversion conversion, IBirExpression value, TypeNode source,
        ReferenceMetadataIndex refs) => conversion switch {
        CharSequenceConversion.String => SourceWrapAdapter(value),
        CharSequenceConversion.NullableString => SourceWrapAdapterNullable(value, source, refs.CharSequenceRepresentation),
        CharSequenceConversion.StringBuilder => SourceWrapBuilder(value),
        CharSequenceConversion.NullableStringBuilder => SourceWrapAdapterNullable(value, source, refs.CharSequenceRepresentation, SourceWrapBuilder),
        _ => null,
    };

    static BirNew SourceWrapBuilder(IBirExpression value) => SourceWrapAdapter(CharSeqStringLowering.Snapshot(value));

    static IBirExpression SourceWrapAdapterNullable(IBirExpression value, TypeNode source, TypeNode target,
        Func<IBirExpression, BirNew> wrap = null)
    {
        IBirExpression read = value;
        BirVariable temp = null;
        if (!ValueStability.IsReReadable(((BirGraphNode)value).Tag))
        {
            var name = "__cswrap$" + System.Threading.Interlocked.Increment(ref _counter);
            temp = new BirVariable { Name = name, Type = BirGraphValue.CopyType(source),
                Init = OptionalField<IBirExpression>.Of(value) };
            read = new BirLocal { Name = name };
        }
        IBirExpression CopyRead() => (IBirExpression)((BirGraphValue)read).DeepClone();
        BirConstant Null() => new() { Type = target, Value = new BirLiteral.NullLiteral() };
        var core = new BirConditional {
            Type = target, Cond = new BirBinaryOperation { Op = "===", Lhs = OptionalField<IBirExpression>.Of(CopyRead()), Rhs = Null() },
            Then = Null(), Else = (wrap ?? SourceWrapAdapter)(CopyRead()),
        };
        return temp == null ? core : new BirValueBlock { Stmts = new IBirStatement[] { temp }, Result = core };
    }

    static bool SourceUsesCharSequenceView(BirGraphValue node)
    {
        if (node is IBirExecutablePayload) return false;
        var found = false;
        node.VisitOwnTypeFields((_, type) => BirGraphNameFields.VisitTypeNodes(type, part => found |= IsCharSeqT(part)));
        node.VisitChildren(child => { if (!found) found = SourceUsesCharSequenceView(child); });
        return found;
    }

    // Whole-source and newly materialized-return paths publish this same
    // owning declaration. Its signatures and optional facts are fixed here;
    // later member/type binding still owns their physical resolution.
    static BirClassDefinition BuildAdapterDeclaration(ReferenceMetadataIndex refs)
    {
        TypeNode T(string name) => new TypeNode.Fqn(name);
        TypeNode charSequence = refs.CharSequenceRepresentation;
        BirLocal Local(string name) => new() { Name = name };
        var storage = new BirFieldDeclaration { Name = "value", Type = T("kotlin.String"), Vis = "internal" };
        BirFieldGet ReadStorage() => LocalFieldDefinitions.Select(
            new BirFieldGet { OwnerType = T(Adapter), Recv = new BirThis(), Name = storage.Name }, storage);
        BirFunctionDeclaration Method(string name, TypeNode ret, BirParameter[] parameters, IBirExpression result,
            bool @override = false, bool @virtual = true) => new() {
            Name = name, Static = false, Override = @override, Virtual = @virtual, Abstract = false,
            Vis = "public", Params = parameters, Ret = ret,
            Body = new IBirStatement[] { new BirReturn { Value = OptionalField<IBirExpression>.Of(result) } },
        };
        var value = Method("value", T("kotlin.String"), Array.Empty<BirParameter>(), ReadStorage(), @virtual: false);
        value.PropertyName = "value"; value.PropertyAccessor = "get"; value.PropertyAssociation = "string-value";
        BirCallInstance Value() => ClrMemberResolution.SelectedPhysicalInstanceCall(
            T(Adapter), value, new BirThis(), [], [], default) with { Virtual = false, Prop = "get" };
        var get = Method("get", T("kotlin.Char"), new[] { new BirParameter { Name = "index", Type = T("kotlin.Int") } },
            ClrMemberResolution.Authored(refs, new BirNativeInstance { Type = T("System.String"), Method = "get_Chars", ArgTypes = new[] { T("System.Int32") },
                Ret = T("System.Char"), Recv = Value(), Args = new IBirExpression[] { Local("index") } }));
        get.Mods = new BirModifiers { Operator = true }; get.Attrs = Array.Empty<BirAttribute>();
        var subsequence = Method("subSequence", charSequence, new[] {
            new BirParameter { Name = "startIndex", Type = T("kotlin.Int") }, new BirParameter { Name = "endIndex", Type = T("kotlin.Int") },
        }, SourceAdapterConstruction(ClrMemberResolution.Authored(refs, new BirNativeInstance { Type = T("System.String"), Method = "Substring",
            ArgTypes = new[] { T("System.Int32"), T("System.Int32") }, Ret = T("System.String"), Recv = Value(),
            Args = new IBirExpression[] { Local("startIndex"), new BirBinaryOperation { Op = "-", Lhs = Local("endIndex"), Rhs = Local("startIndex") } } })));
        subsequence.Attrs = Array.Empty<BirAttribute>();
        var length = Method("length", T("kotlin.Int"), Array.Empty<BirParameter>(),
            ClrMemberResolution.Authored(refs, new BirPropertyGet {
                Type = ClrMemberResolution.CoreOwner(refs, "System.String"), Name = "Length",
                Ret = T("System.Int32"), Static = false, Recv = Value(),
            }), @override: true);
        length.PropertyName = "length"; length.PropertyAccessor = "get"; length.PropertyAssociation = "string-length";
        return new BirClassDefinition {
            Name = Adapter, Kind = "class", Generated = true, Abstract = false, Vis = "public", Base = OptionalField<TypeNode>.Null,
            Interfaces = new[] { charSequence }, Fields = new[] { storage },
            Ctors = new[] { new BirConstructor { Params = new[] { new BirParameter { Name = "value", Type = T("kotlin.String") } },
                BaseArgs = OptionalField<IBirExpression[]>.Null, ThisArgs = OptionalField<IBirExpression[]>.Null, Vis = "public",
                Body = new IBirStatement[] { LocalFieldDefinitions.Select(new BirSetField {
                    OwnerType = T(Adapter), Recv = new BirThis(), Name = storage.Name, Value = Local("value"),
                }, storage) } } },
            Methods = new[] { get, subsequence, value, length,
                Method(PhysicalWrap, charSequence, [new BirParameter { Name = "text", Type = T("object") }],
                    SourceRestoreErasedCharSequence(Local("text"), charSequence, refs), @virtual: false) with {
                        Static = true, Vis = "internal", LocalMethodDefinition = _physicalWrapDefinition = new MethodDefinitionIdentity(),
                    },
                ClrMemberResolution.AuthoredClrObjectOverride(refs,
                    Method(nameof(object.ToString), T("kotlin.String"), Array.Empty<BirParameter>(), ReadStorage(), @override: true),
                    nameof(object.ToString)) },
            Properties = new[] {
                new BirPropertyDeclaration { Name = "value", Type = T("kotlin.String"), KotlinAccessors = new[] { "get" }, PropertyAssociation = "string-value" },
                new BirPropertyDeclaration { Name = "length", Type = T("kotlin.Int"), KotlinAccessors = new[] { "get" }, PropertyAssociation = "string-length" },
            }, Attrs = Array.Empty<BirAttribute>(),
        };
    }
}
