using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Both receiver snapshots and native array exposure branch on typeof(T),
// without inspecting (or boxing) the value of T.
static class PhysicalTypeKindTest
{
    internal static BirMemberReference Bind(ReferenceMetadataIndex references, string property = nameof(System.Type.IsValueType))
    {
        var owner = references.PlatformDefinition("System.Type");
        return BirMemberReference.FromPhysical(ClrMemberResolution.MemberRefOf(null, references,
            owner.GetProperty(property).GetMethod, MemberRefNode.Kinds.Method, owner, null));
    }

    internal static BirNativeInstance Read(TypeNode type, BirMemberReference getter) => new() {
        Type = ClrMemberResolution.ExactDeclaringOwner(getter), Method = getter.Name, Recv = new BirClassReference { Type = type },
        Args = Array.Empty<IBirExpression>(), ArgTypes = Array.Empty<TypeNode>(), Ret = getter.ReturnType,
        Dispatch = "callvirt", MemberRef = getter,
    };

    // For a constrained call, evaluation snapshots a reference receiver but
    // preserves the original location of a value receiver across later arguments.
    internal static IBirExpression ReceiverAddress(TypeNode type, IBirExpression isValue, IBirExpression location,
        BirLocalBinding snapshot, ExecutableLabelBindings.Frame frame) => new BirConditional {
        Type = new TypeNode.ByRef(type), Cond = OptionalField<IBirExpression>.Of(isValue),
        Then = new BirByRefOf { Inner = OptionalField<IBirExpression>.Of(location) },
        Else = new BirValueBlock {
            // The second occurrence owns its internal declarations, but still
            // designates the same enclosing storage and other free bindings.
            Stmts = new IBirStatement[] { new BirSetLocal {
                Binding = snapshot,
                Value = OptionalField<IBirExpression>.Of(frame.Instantiate(location)),
            } },
            Result = new BirByRefOf { Inner = new BirLocal { Binding = snapshot } },
        },
    };
}

// Author empty-stack evaluation sites on the owning physical graph. Operands are
// selected by their declared node roles, never by JSON keys or apparent shape.
static partial class TypedPhysicalOperandNormalization
{
    // Q4: a moved operand may overwrite a local before its original slot is read.
    internal static bool CanStayInSlot(IBirExpression value, bool laterMayWrite) =>
        value is BirConstant or BirThis || !laterMayWrite && value is BirLocal;

    internal static void Apply(BirGraphValue root, ValueTypeOracle isValue,
        Func<BirGraphValue, IReadOnlyDictionary<BirLocalBinding, TypeNode>, TypeNode> typeOf,
        ReferenceMetadataIndex references)
    {
        new Normalizer(isValue ?? (_ => false), typeOf, PhysicalTypeKindTest.Bind(references))
            .Walk(root, new Dictionary<BirLocalBinding, TypeNode>());
    }

    readonly record struct Operand(Func<IBirExpression> Read, Action<IBirExpression> Write,
        bool Location = false, TypeNode Element = null, bool Receiver = false);
    sealed record Sequence(Operand[] Operands, bool BeginsEmpty, bool SpillWholeStream = false);
    readonly record struct StatementList(OptionalField<IBirStatement[]> Value,
        Action<OptionalField<IBirStatement[]>> Write, bool Body = true);

    static Operand Slot(Func<OptionalField<IBirExpression>> read, Action<OptionalField<IBirExpression>> write)
        => new(() => read().OrDefault(), value => write(OptionalField<IBirExpression>.Of(value)));
    static Operand[] Slots(IBirExpression[] values) => values == null ? [] : values.Select((_, index) =>
        new Operand(() => values[index], value => values[index] = value)).ToArray();
    sealed class Normalizer(ValueTypeOracle isValue,
        Func<BirGraphValue, IReadOnlyDictionary<BirLocalBinding, TypeNode>, TypeNode> typeOf,
        BirMemberReference isValueType)
    {
        ExecutableLabelBindings.Frame labels;

        // A list gets one private environment, with declarations becoming visible
        // only after their initializers. Sibling blocks never share mutable locals.
        internal void Walk(BirGraphValue node, IReadOnlyDictionary<BirLocalBinding, TypeNode> outer)
        {
            if (node is IBirExecutablePayload) return;
            if (node is not (BirFunctionDeclaration or BirConstructor or BirClosureDefinition or BirFieldDeclaration))
            {
                WalkNode(node, outer);
                return;
            }
            var enclosing = labels;
            labels = new(node);
            try { WalkNode(node, outer); }
            finally { labels = enclosing; }
        }

        void WalkNode(BirGraphValue node, IReadOnlyDictionary<BirLocalBinding, TypeNode> outer)
        {
            labels?.Observe(node);
            var scope = FrameScope(node, outer);
            var lists = Lists(node);
            if (lists.Length == 0) node.VisitChildSlots(child => Walk(child.Value, scope));
            else
            {
                var statements = new HashSet<BirGraphValue>(ReferenceEqualityComparer.Instance);
                foreach (var list in lists)
                    foreach (var statement in list.Value.OrEmpty()) statements.Add((BirGraphValue)statement);
                node.VisitChildSlots(child =>
                {
                    if (statements.Contains(child.Value)) return;
                    var childScope = node is BirValueBlock block && ReferenceEquals(child.Value, block.Result.OrDefault())
                        ? BlockScope(block, scope) : scope;
                    Walk(child.Value, childScope);
                });
            }
            foreach (var list in lists)
            {
                if (!list.Value.HasValue) continue;
                var bodyScope = list.Body ? BodyScope(node, scope) : scope;
                WalkList(list.Value.Value, bodyScope);
                list.Write(HoistList(list.Value.Value, bodyScope));
            }

            if (node is BirConstructor constructor)
            {
                NormalizeDelegation(constructor, constructor.BaseArgs, scope);
                NormalizeDelegation(constructor, constructor.ThisArgs, scope);
            }
            switch (node)
            {
                case BirWhile value: AtSite(Slot(() => value.Cond, v => value.Cond = v), scope); break;
                case BirBranchIf value: AtSite(Slot(() => value.Cond, v => value.Cond = v), scope); break;
                case BirBranch value: AtSite(Slot(() => value.Cond, v => value.Cond = v), scope); break;
                case BirConditional value:
                    AtSite(Slot(() => value.Cond, v => value.Cond = v), scope);
                    AtSite(Slot(() => value.Then, v => value.Then = v), scope);
                    AtSite(Slot(() => value.Else, v => value.Else = v), scope);
                    break;
            }
        }

        void WalkList(IBirStatement[] values, IReadOnlyDictionary<BirLocalBinding, TypeNode> outer)
        {
            var scope = new Dictionary<BirLocalBinding, TypeNode>(outer);
            foreach (var value in values)
            {
                Walk((BirGraphValue)value, scope);
                Declare(value, scope);
            }
        }

        IBirStatement[] HoistList(IBirStatement[] values, IReadOnlyDictionary<BirLocalBinding, TypeNode> outer)
        {
            var result = new List<IBirStatement>();
            var scope = new Dictionary<BirLocalBinding, TypeNode>(outer);
            foreach (var statement in values)
            {
                var prefix = new List<IBirStatement>();
                switch (statement)
                {
                    case BirVariable value: Child(Slot(() => value.Init, v => value.Init = v), prefix, scope); break;
                    case BirSetLocal value: Child(Slot(() => value.Value, v => value.Value = v), prefix, scope); break;
                    case BirReturn value: Child(Slot(() => value.Value, v => value.Value = v), prefix, scope); break;
                    case BirThrow value: Child(Slot(() => value.Value, v => value.Value = v), prefix, scope); break;
                    case BirExpressionStatement value: Child(Slot(() => value.Expr, v => value.Expr = v), prefix, scope); break;
                    case BirSetField value: Ordered(Plan(value, true), prefix, scope); break;
                    case BirForArray value: Child(Slot(() => value.Array, v => value.Array = v), prefix, scope); break;
                    case BirForRange value: Child(Slot(() => value.Range, v => value.Range = v), prefix, scope); break;
                }
                result.AddRange(prefix);
                result.Add(statement);
                Declare(statement, scope);
            }
            return result.ToArray();
        }

        static void Declare(IBirStatement statement, IDictionary<BirLocalBinding, TypeNode> scope)
        {
            if (statement is BirVariable { Binding.HasValue: true, Type.HasValue: true } variable)
                scope[variable.Binding.Value] = variable.Type.Value;
        }

        static IReadOnlyDictionary<BirLocalBinding, TypeNode> FrameScope(BirGraphValue node,
            IReadOnlyDictionary<BirLocalBinding, TypeNode> outer)
        {
            var parameters = node switch
            {
                BirFunctionDeclaration value => value.Params.OrEmpty().Select(p => (p.Binding, p.Type)),
                BirConstructor value => value.Params.OrEmpty().Select(p => (p.Binding, p.Type)),
                BirClosureDefinition value => value.Params.OrEmpty().Select(p => (p.Binding, p.Type)),
                BirNewSuspendLambda value => value.Params.OrEmpty().Select(p => (p.Binding, p.Type)),
                BirInlineLambda value => value.Params.OrEmpty().Select(p => (p.Binding, p.Type)),
                _ => null,
            };
            if (parameters == null) return outer;
            var scope = new Dictionary<BirLocalBinding, TypeNode>(outer);
            foreach (var (name, type) in parameters)
                if (name.HasValue && type.HasValue) scope[name.Value] = type.Value;
            return scope;
        }

        static IReadOnlyDictionary<BirLocalBinding, TypeNode> BodyScope(BirGraphValue node,
            IReadOnlyDictionary<BirLocalBinding, TypeNode> outer)
        {
            var scope = outer;
            if (node is BirConstructor { PreStmts.HasValue: true } constructor)
            {
                var prefix = new Dictionary<BirLocalBinding, TypeNode>(outer);
                foreach (var statement in constructor.PreStmts.Value) Declare(statement, prefix);
                scope = prefix;
            }
            var (name, type) = node switch
            {
                BirCatch value => (value.Binding.OrDefault(), value.ExcType.OrDefault()),
                BirForArray value => (value.Binding.OrDefault(), value.Elem.OrDefault()),
                BirFor value => (value.Binding.OrDefault(), new TypeNode.Fqn("System.Int32")),
                BirForRange value => (value.Binding.OrDefault(), new TypeNode.Fqn("System.Int32")),
                _ => ((BirLocalBinding)null, (TypeNode)null),
            };
            if (name == null || type == null) return scope;
            var body = new Dictionary<BirLocalBinding, TypeNode>(scope) { [name] = type };
            return body;
        }

        static IReadOnlyDictionary<BirLocalBinding, TypeNode> BlockScope(BirValueBlock block,
            IReadOnlyDictionary<BirLocalBinding, TypeNode> outer)
        {
            var scope = new Dictionary<BirLocalBinding, TypeNode>(outer);
            foreach (var statement in block.Stmts.OrEmpty()) Declare(statement, scope);
            return scope;
        }

        static StatementList[] Lists(BirGraphValue node) => node switch
        {
            BirFunctionDeclaration value => [new(value.Body, body => value.Body = body)],
            BirConstructor value => [new(value.Body, body => value.Body = body), new(value.PreStmts, body => value.PreStmts = body, false)],
            BirClosureDefinition value => [new(value.Body, body => value.Body = body)],
            BirNewSuspendLambda value => [new(value.Body, body => value.Body = body)],
            BirInlineLambda value => [new(value.Body, body => value.Body = body)],
            BirValueBlock value => [new(value.Stmts, body => value.Stmts = body, false)],
            BirBlock value => [new(value.Body, body => value.Body = body)],
            BirCatch value => [new(value.Body, body => value.Body = body)],
            BirTry value => [new(value.Body, body => value.Body = body), new(value.Finally, body => value.Finally = body, false)],
            BirBranch value => [new(value.Body, body => value.Body = body)],
            BirWhile value => [new(value.Body, body => value.Body = body)],
            BirFor value => [new(value.Body, body => value.Body = body)],
            BirForArray value => [new(value.Body, body => value.Body = body)],
            BirForIn value => [new(value.Body, body => value.Body = body)],
            BirForRange value => [new(value.Body, body => value.Body = body)],
            _ => [],
        };

        void NormalizeDelegation(BirConstructor constructor, OptionalField<IBirExpression[]> arguments,
            IReadOnlyDictionary<BirLocalBinding, TypeNode> outer)
        {
            if (!arguments.HasValue) return;
            var signature = constructor.BaseCtorRef.OrDefault()?.ParameterTypes.OrDefault()
                ?? constructor.DelegationSig.OrDefault();
            var operands = Slots(arguments.Value).Select((slot, index) => signature != null
                && index < signature.Length && signature[index] is TypeNode.ByRef reference
                    ? slot with { Location = true, Element = reference.Of } : slot).ToArray();
            var prefix = new List<IBirStatement>();
            Ordered(new(operands, false), prefix, BodyScope(constructor, outer));
            if (prefix.Count != 0) constructor.PreStmts = constructor.PreStmts.OrEmpty().Concat(prefix).ToArray();
        }

        void Child(Operand slot, List<IBirStatement> prefix, IReadOnlyDictionary<BirLocalBinding, TypeNode> scope)
        {
            if (slot.Read() is { } value) slot.Write(Hoist(value, prefix, true, scope));
        }

        void AtSite(Operand slot, IReadOnlyDictionary<BirLocalBinding, TypeNode> scope)
        {
            if (slot.Read() is not { } value) return;
            var prefix = new List<IBirStatement>();
            var result = Hoist(value, prefix, true, scope);
            slot.Write(prefix.Count == 0 ? result : new BirValueBlock { Stmts = prefix.ToArray(),
                Result = OptionalField<IBirExpression>.Of(result) });
        }

        IBirExpression Hoist(IBirExpression expression, List<IBirStatement> prefix, bool atEmpty,
            IReadOnlyDictionary<BirLocalBinding, TypeNode> scope)
        {
            if (expression == null) return null;
            var node = (BirGraphValue)expression;
            if (!atEmpty && RunsStackBoundary(node))
                return Spill(Hoist(expression, prefix, true, scope), prefix, scope);
            switch (node)
            {
                case BirValueBlock block:
                    AtSite(Slot(() => block.Result, v => block.Result = v), BlockScope(block, scope));
                    return expression;
                case BirConditional conditional:
                    AtSite(Slot(() => conditional.Cond, v => conditional.Cond = v), scope);
                    AtSite(Slot(() => conditional.Then, v => conditional.Then = v), scope);
                    AtSite(Slot(() => conditional.Else, v => conditional.Else = v), scope);
                    return expression;
            }
            if (Plan(node, atEmpty) is { } plan) Ordered(plan, prefix, scope);
            else foreach (var child in EagerChildren(node))
                child.Replace((BirGraphValue)Hoist((IBirExpression)child.Value, prefix, atEmpty, scope));
            return expression;
        }

        Sequence Named(BirGraphValue node, bool atEmpty, bool firstIsReceiver, params Operand[] operands)
        {
            var present = operands.Where(operand => operand.Read() != null).ToArray();
            if (firstIsReceiver && operands.Length > 0 && operands[0].Read() != null
                && CallEvalLowering.ReceiverNeedsAddress(node, isValue))
                present[0] = present[0] with { Location = true, Element = ReceiverType(node), Receiver = true };
            return new(present, atEmpty && node is not BirEnumParse);
        }

        Sequence Call(BirGraphValue node, bool atEmpty, Operand? receiver, IBirExpression[] arguments,
            TypeNode[] signature)
        {
            var operands = new List<Operand>();
            if (receiver is { } recv && recv.Read() != null)
                operands.Add(recv with { Location = CallEvalLowering.ReceiverNeedsAddress(node, isValue),
                    Element = ReceiverType(node), Receiver = true });
            var args = Slots(arguments);
            for (var index = 0; index < args.Length; index++)
                operands.Add(signature != null && index < signature.Length && signature[index] is TypeNode.ByRef reference
                    ? args[index] with { Location = true, Element = reference.Of } : args[index]);
            return new(operands.ToArray(), atEmpty);
        }

        Sequence Plan(BirGraphValue node, bool atEmpty) => node switch
        {
            BirBinaryOperation v => Named(v, atEmpty, false, Slot(() => v.Lhs, x => v.Lhs = x), Slot(() => v.Rhs, x => v.Rhs = x)),
            BirArrayGet v => Named(v, atEmpty, false, Slot(() => v.Array, x => v.Array = x), Slot(() => v.Index, x => v.Index = x)),
            BirArraySet v => Named(v, atEmpty, false, Slot(() => v.Array, x => v.Array = x), Slot(() => v.Index, x => v.Index = x), Slot(() => v.Value, x => v.Value = x)),
            BirObjectEquals v => Named(v, atEmpty, false, Slot(() => v.Lhs, x => v.Lhs = x), Slot(() => v.Rhs, x => v.Rhs = x)),
            BirObjectMethod v => Named(v, atEmpty, true, Slot(() => v.Recv, x => v.Recv = x), Slot(() => v.Arg, x => v.Arg = x)),
            BirFieldSetExpression v => Named(v, atEmpty, true, Slot(() => v.Recv, x => v.Recv = x), Slot(() => v.Value, x => v.Value = x)),
            BirSetField v => Named(v, atEmpty, true, Slot(() => v.Recv, x => v.Recv = x), Slot(() => v.Value, x => v.Value = x)),
            BirPropertySet v => Named(v, atEmpty, true, Slot(() => v.Recv, x => v.Recv = x), Slot(() => v.Value, x => v.Value = x)),
            BirEventAdd v => Named(v, atEmpty, true, Slot(() => v.Recv, x => v.Recv = x), Slot(() => v.Handler, x => v.Handler = x)),
            BirEventRemove v => Named(v, atEmpty, true, Slot(() => v.Recv, x => v.Recv = x), Slot(() => v.Handler, x => v.Handler = x)),
            BirStackGet v => Named(v, atEmpty, false, Slot(() => v.Index, x => v.Index = x), Slot(() => v.Len, x => v.Len = x), Slot(() => v.Ptr, x => v.Ptr = x)),
            BirStackSet v => Named(v, atEmpty, false, Slot(() => v.Index, x => v.Index = x), Slot(() => v.Len, x => v.Len = x), Slot(() => v.Ptr, x => v.Ptr = x), Slot(() => v.Value, x => v.Value = x)),
            BirStackAsSpan v => Named(v, atEmpty, false, Slot(() => v.Ptr, x => v.Ptr = x), Slot(() => v.Len, x => v.Len = x)),
            BirByRefStore v => Named(v, atEmpty, false, Slot(() => v.Ptr, x => v.Ptr = x), Slot(() => v.Value, x => v.Value = x)),
            BirNewArrayInit v => Named(v, atEmpty, false, Slot(() => v.Size, x => v.Size = x), Slot(() => v.Init, x => v.Init = x)),
            BirEnumParse v => Named(v, atEmpty, false, Slot(() => v.Arg, x => v.Arg = x)),
            BirConcat v => new(Slots(v.Parts.OrDefault()), false),
            BirNewClosure v => new(Slots(v.Captures.OrDefault()), atEmpty),
            BirNewSam v => new(Slots(v.Captures.OrDefault()), atEmpty),
            BirNewArray v => new(Slots(v.Elems.OrDefault()), false, true),
            BirSpreadConcat v => new(v.Parts.OrEmpty().Where(part => part.E.HasValue)
                .Select(part => Slot(() => part.E, x => part.E = x)).ToArray(), false, true),
            BirCallStatic v => Call(v, atEmpty, null, v.Args.OrDefault(), v.ArgTypes.OrDefault() ?? v.ShapeTypes.OrDefault() ?? v.Sig.OrDefault() ?? v.MemberRef.OrDefault()?.ParameterTypes.OrDefault()),
            BirCallInstance v => Call(v, atEmpty, Slot(() => v.Recv, x => v.Recv = x), v.Args.OrDefault(), v.ArgTypes.OrDefault() ?? v.ShapeTypes.OrDefault() ?? v.Sig.OrDefault() ?? v.MemberRef.OrDefault()?.ParameterTypes.OrDefault()),
            BirCallLocal v => Call(v, atEmpty, null, v.Args.OrDefault(), v.Sig.OrDefault()),
            BirNew v => Call(v, atEmpty, null, v.Args.OrDefault(), v.ArgTypes.OrDefault() ?? v.MemberRef.OrDefault()?.ParameterTypes.OrDefault()),
            BirNewClr v => Call(v, atEmpty, null, v.Args.OrDefault(), v.ArgTypes.OrDefault() ?? v.MemberRef.OrDefault()?.ParameterTypes.OrDefault()),
            BirConstrainedCall v => Call(v, atEmpty, Slot(() => v.Recv, x => v.Recv = x), v.Args.OrDefault(), v.ArgTypes.OrDefault() ?? v.Sig.OrDefault() ?? v.MemberRef.OrDefault()?.ParameterTypes.OrDefault()),
            BirGenericStatic v => Call(v, atEmpty, null, v.Args.OrDefault(), v.MemberRef.OrDefault()?.ParameterTypes.OrDefault()),
            BirGenericInstance v => Call(v, atEmpty, Slot(() => v.Recv, x => v.Recv = x), v.Args.OrDefault(), v.MemberRef.OrDefault()?.ParameterTypes.OrDefault()),
            BirNativeStatic v => Call(v, atEmpty, Slot(() => v.Recv, x => v.Recv = x), v.Args.OrDefault(), v.ArgTypes.OrDefault() ?? v.Sig.OrDefault() ?? v.MemberRef.OrDefault()?.ParameterTypes.OrDefault()),
            BirNativeInstance v => Call(v, atEmpty, Slot(() => v.Recv, x => v.Recv = x), v.Args.OrDefault(), v.ArgTypes.OrDefault() ?? v.Sig.OrDefault() ?? v.MemberRef.OrDefault()?.ParameterTypes.OrDefault()),
            BirDelegateInvoke v => Call(v, atEmpty, Slot(() => v.Recv, x => v.Recv = x), v.Args.OrDefault(), v.InvokeRef.OrDefault()?.ParameterTypes.OrDefault()),
            BirFieldGet v => Call(v, atEmpty, Slot(() => v.Recv, x => v.Recv = x), null, v.Sig.OrDefault() ?? v.MemberRef.OrDefault()?.ParameterTypes.OrDefault()),
            BirPropertyGet v => Call(v, atEmpty, Slot(() => v.Recv, x => v.Recv = x), null, v.Sig.OrDefault() ?? v.MemberRef.OrDefault()?.ParameterTypes.OrDefault()),
            BirNewBoundDelegate v => Call(v, atEmpty, Slot(() => v.Recv, x => v.Recv = x), null, v.ArgTypes.OrDefault() ?? v.Sig.OrDefault() ?? v.MemberRef.OrDefault()?.ParameterTypes.OrDefault() ?? v.InvokeRef.OrDefault()?.ParameterTypes.OrDefault()),
            BirBoundClrDelegate v => Call(v, atEmpty, Slot(() => v.Recv, x => v.Recv = x), null, v.Sig.OrDefault() ?? v.MemberRef.OrDefault()?.ParameterTypes.OrDefault()),
            BirLateinitGet v => Call(v, atEmpty, Slot(() => v.Recv, x => v.Recv = x), null, null),
            BirLateinitIsInitialized v => Call(v, atEmpty, Slot(() => v.Recv, x => v.Recv = x), null, null),
            BirEventGet v => Call(v, atEmpty, Slot(() => v.Recv, x => v.Recv = x), null, null),
            BirEventRaise v => Call(v, atEmpty, Slot(() => v.Recv, x => v.Recv = x), v.Args.OrDefault(), null),
            _ => null,
        };

        static TypeNode ReceiverType(BirGraphValue node) => node switch
        {
            BirConstrainedCall value => value.RecvType.OrDefault(),
            BirCallInstance value => value.OwnerType.OrDefault(),
            BirFieldGet value => value.OwnerType.OrDefault() ?? value.Type.OrDefault(),
            BirFieldSetExpression value => value.OwnerType.OrDefault() ?? value.Type.OrDefault(),
            BirSetField value => value.OwnerType.OrDefault() ?? value.Type.OrDefault(),
            BirNativeInstance value => value.Type.OrDefault(),
            BirNativeStatic value => value.Type.OrDefault(),
            BirGenericInstance value => value.Type.OrDefault(),
            BirPropertyGet value => value.Type.OrDefault(),
            BirPropertySet value => value.Type.OrDefault(),
            BirEventAdd value => value.Type.OrDefault(),
            BirEventRemove value => value.Type.OrDefault(),
            BirNewBoundDelegate value => value.OwnerType.OrDefault(),
            BirBoundClrDelegate value => value.Type.OrDefault(),
            BirLateinitGet value => value.OwnerType.OrDefault(),
            BirLateinitIsInitialized value => value.OwnerType.OrDefault(),
            BirEventGet value => value.Type.OrDefault(),
            BirEventRaise value => value.Type.OrDefault(),
            _ => null,
        };

        void Ordered(Sequence sequence, List<IBirStatement> prefix, IReadOnlyDictionary<BirLocalBinding, TypeNode> scope)
        {
            var lastHoist = -1;
            var operands = sequence.Operands;
            for (var index = 0; index < operands.Length; index++)
                if (WillHoist((BirGraphValue)operands[index].Read(), index == 0 && sequence.BeginsEmpty)) lastHoist = index;
            for (var index = 0; index < operands.Length; index++)
            {
                var slot = operands[index];
                var value = slot.Read();
                if (slot.Location && lastHoist >= index)
                    value = Address(value, slot.Element, prefix, scope, slot.Receiver);
                var resolved = Hoist(value, prefix, index == 0 && sequence.BeginsEmpty, scope);
                if (!slot.Location && lastHoist >= 0 && (sequence.SpillWholeStream || index < lastHoist))
                    resolved = Spill(resolved, prefix, scope);
                slot.Write(resolved);
            }
        }

        IBirExpression Address(IBirExpression location, TypeNode declaredType, List<IBirStatement> prefix,
            IReadOnlyDictionary<BirLocalBinding, TypeNode> scope, bool receiver)
        {
            var resolved = Hoist(location, prefix, true, scope);
            var type = typeOf((BirGraphValue)resolved, scope) ?? declaredType
                ?? throw new InvalidOperationException("bir2cir: an ordered address operand has no declared element type");
            if (!CallEvalLowering.IsLvalueFormer((BirGraphValue)resolved) && type is not TypeNode.ByRef
                || receiver && type is TypeNode.Fqn concrete && !isValue(concrete))
                resolved = Spill(resolved, prefix, scope);
            var reference = type is TypeNode.ByRef ? type : new TypeNode.ByRef(type);
            IBirExpression address;
            if (receiver && type is TypeNode.Tv)
            {
                var snapshot = new BirVariable { Type = type };
                prefix.Add(snapshot);
                address = PhysicalTypeKindTest.ReceiverAddress(type, PhysicalTypeKindTest.Read(type, isValueType),
                    resolved, snapshot.Binding.Value, labels);
            }
            else address = new BirByRefOf { Inner = OptionalField<IBirExpression>.Of(resolved) };
            var pointer = new BirVariable { Type = reference, Init = OptionalField<IBirExpression>.Of(address) };
            prefix.Add(pointer);
            return new BirByRefLoad { Ptr = new BirLocal { Binding = pointer.Binding }, Elem = reference is TypeNode.ByRef byref ? byref.Of : type };
        }

        IBirExpression Spill(IBirExpression expression, List<IBirStatement> prefix,
            IReadOnlyDictionary<BirLocalBinding, TypeNode> scope)
        {
            if (CanStayInSlot(expression, laterMayWrite: true)) return expression;
            var node = (BirGraphValue)expression;
            var type = typeOf(node, scope) ?? throw new NotSupportedException(
                $"bir2cir: physical operand normalization: the `{(node as BirGraphNode)?.Tag ?? "?"}` operand moved across a stack boundary "
                + "carries no static type, so the temporary that holds its value across the hoist would be untyped. "
                + "An earlier lowering dropped the operand's type, or its node kind needs an arm in bir-common/NodeType.cs.");
            var temporary = new BirVariable { Type = type, Init = OptionalField<IBirExpression>.Of(expression) };
            prefix.Add(temporary);
            return new BirLocal { Binding = temporary.Binding, Sty = type };
        }

        bool WillHoist(BirGraphValue node, bool atEmpty)
        {
            if (node == null) return false;
            if (!atEmpty && RunsStackBoundary(node)) return true;
            if (node is BirValueBlock or BirConditional) return false;
            if (Plan(node, atEmpty) is { } plan)
            {
                for (var index = 0; index < plan.Operands.Length; index++)
                    if (WillHoist((BirGraphValue)plan.Operands[index].Read(), index == 0 && plan.BeginsEmpty)) return true;
                return false;
            }
            return EagerChildren(node).Any(child => WillHoist(child.Value, atEmpty));
        }

        // Generated frame roles exclude deferred bodies while retaining caller-side
        // captures. Statement arrays are separate evaluation sites, not operands.
        static BirGraphSlot[] EagerChildren(BirGraphValue node)
        {
            var lists = Lists(node);
            var statements = lists.Length == 0 ? null : lists.SelectMany(list => list.Value.OrEmpty())
                .Cast<BirGraphValue>().ToHashSet(ReferenceEqualityComparer.Instance);
            List<BirGraphSlot> children = null;
            node.VisitCurrentFrameSlots(child =>
            {
                if (child.Value is IBirExpression && statements?.Contains(child.Value) != true)
                    (children ??= new()).Add(child);
            });
            return children?.ToArray() ?? [];
        }

        // CIL enters a protected region, returns, leaves the expression and runs localloc
        // only with an empty stack. A throw discards the stack, and a conditional branch
        // stays inside its own expression.
        static bool RunsStackBoundary(BirGraphValue node)
        {
            if (node is IBirExecutablePayload) return false;
            if (node is BirTry or BirReturn or BirReturnExpression or BirBreak or BirContinue or BirGoto
                or BirStackAllocation) return true;
            var boundary = false;
            node.VisitCurrentFrameSlots(child => { if (!boundary) boundary = RunsStackBoundary(child.Value); });
            return boundary;
        }
    }
}
