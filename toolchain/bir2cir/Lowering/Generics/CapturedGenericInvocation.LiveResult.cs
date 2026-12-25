using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class CapturedGenericInvocation
{
    internal readonly record struct BorrowedLocal(TypeNode Type, string Name);

    static string VariableDisplayName(BirVariable variable) =>
        variable.SourceLocal.OrDefault()?.SourceName.OrDefault() ?? variable.Name.OrDefault();

    // The continuation is a lexical method so its private members and return
    // statements keep their meaning. Only the adapter ever names the opened
    // native type. Ordinary caller locals are borrowed, not copied back.
    internal sealed class LiveResultUse(BirGraphValue producer, BirVariable location, int position,
        BirFunctionDeclaration enclosing, TypeNode.Fqn owner, string helper,
        Dictionary<BirLocalBinding, BorrowedLocal> free, bool receiver, bool valueOwner, BirTypeParameter[] ownerFrame)
    {
        internal BirGraphValue Producer => producer;
        internal string LexicalOwner => owner.Name;
        internal BirGraphValue Replacement;
        TypeNode liftedResult;
        BirFunctionDeclaration continuation;
        readonly HashSet<BirLocalBinding> exactLocals = new() { location.Binding.Value };
        Dictionary<BirLocalBinding, BirParameter> borrowedInputs;
        TypeNode Element => ((TypeNode.ByRef)liftedResult).Of;
        internal TypeNode InInvoke(TypeNode type) => Map(type, v => new TypeNode.Tv("method",
            v.Scope == "type" ? v.I : ownerFrame.Length + v.I));
        internal TypeNode[] InvokeArguments => (owner.Args ?? []).Concat(enclosing.TypeParams.OrEmpty()
            .Select((_, i) => (TypeNode)new TypeNode.Tv("method", i))).ToArray();
        internal BirTypeParameter[] InvokeFrame => ownerFrame.Concat(enclosing.TypeParams.OrEmpty()).Select((p,i) => {
            var param = CloneParameter(p, InInvoke);
            param.Name = "C" + i; param.Variance = default; return param;
        }).ToArray();
        static bool HoldsReference(TypeNode type) => SignatureValueTypes.Of(type) is TypeNode.ByRef;
        static TypeNode Reference(TypeNode type) => HoldsReference(type) ? type : new TypeNode.ByRef(type);
        static BirByRefOf Address(IBirExpression value) => new() { Inner = OptionalField<IBirExpression>.Of(value) };
        internal IEnumerable<(TypeNode Type, IBirExpression Value)> Environment {
            get {
                if (receiver) yield return (valueOwner ? Reference(owner) : owner, new BirThis());
                foreach (var (binding, local) in free)
                    yield return (Reference(local.Type), new BirLocal { Binding = binding, Sty = local.Type });
            }
        }

        internal bool TryClose(TypeNode exact, BirTypeParameter[] adapterFrame, ReferenceMetadataIndex refs, out TypeNode result,
            out Func<IBirExpression, IBirExpression[], IBirExpression> consume)
        {
            result = enclosing.Ret.Value;
            consume = null;
            if (exact is not TypeNode.ByRef && !ByRefLike(exact, refs) || result is TypeNode.ByRef || ByRefLike(result, refs)) return false;
            TypeNode Lift(TypeNode t) => Map(t, v => new TypeNode.Tv("method", enclosing.TypeParams.OrEmpty().Length + v.I));
            liftedResult = Lift(exact);
            var frame = enclosing.TypeParams.OrEmpty().Select(p => (BirTypeParameter)p.DeepClone())
                .Concat(adapterFrame.Select(p => CloneParameter(p, Lift))).ToArray();
            continuation = Method(helper, frame, Signature(), enclosing.Ret.Value, [], !receiver, "internal");
            borrowedInputs = free.Keys.Zip(continuation.Params.Value.Skip(1)).ToDictionary(pair => pair.First, pair => pair.Second);
            foreach (var (binding, input) in borrowedInputs)
                input.Name = free[binding].Name is { } name ? OptionalField<string>.Of(name) : default;
            consume = (value, env) => {
                var resultInput = new BirVariable { Type = exact,
                    Init = OptionalField<IBirExpression>.Of(exact is TypeNode.ByRef ? Address(value) : value) };
                var ret = InInvoke(enclosing.Ret.Value);
                var host = InInvoke(owner);
                var types = InvokeArguments.Skip(ownerFrame.Length).Select(InInvoke)
                    .Concat(adapterFrame.Select((_, i) => (TypeNode)new TypeNode.Tv("type", i))).ToArray();
                var args = new IBirExpression[] { new BirLocal { Binding = resultInput.Binding, Sty = exact } }
                    .Concat(env.Skip(receiver ? 1 : 0)).ToArray();
                IBirExpression use = receiver
                    ? ClrMemberResolution.SelectedPhysicalInstanceCall(host, continuation, env[0], args, Signature(), ret)
                        with { Virtual = false, CalleeRet = enclosing.Ret, TypeArgs = types }
                    : new BirCallStatic { Target = BirStaticTarget.Lowered(host), Method = continuation.Name, Ret = ret,
                        CalleeRet = enclosing.Ret, Sig = Signature(), TypeArgs = types, Args = args,
                        LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(continuation) };
                return new BirValueBlock { Type = ret,
                    Stmts = new IBirStatement[] { resultInput },
                    Result = OptionalField<IBirExpression>.Of(use) };
            };
            return true;
        }

        TypeNode[] Signature() => new[] { liftedResult }.Concat(free.Values.Select(local => Reference(local.Type))).ToArray();

        internal BirFunctionDeclaration Finish(Func<Invocation, BirFunctionDeclaration> localConsumer, ReferenceMetadataIndex refs)
        {
            var body = enclosing.Body.Value;
            // A local copy of the span still has the producer's exact type.
            // Use all definitions of each slot: spelling the same projected
            // type on two independent initializers is not a witness.
            if (liftedResult is not TypeNode.ByRef)
            {
                var inputs = new Dictionary<BirLocalBinding, List<BirLocalBinding>>();
                void Collect(BirGraphValue node)
                {
                    var (binding, value) = node switch {
                        BirVariable v => (v.Binding.OrDefault(), v.Init.OrDefault()),
                        BirSetLocal v => (v.Binding.OrDefault(), v.Value.OrDefault()),
                        _ => ((BirLocalBinding)null, null),
                    };
                    if (binding != null && value != null)
                    {
                        if (!inputs.TryGetValue(binding, out var defs)) inputs.Add(binding, defs = []);
                        defs.Add((SourceScopeBinding.Value(value) as BirLocal)?.Binding.OrDefault());
                    }
                    if (node is not (IBirExecutablePayload or BirMemberReference))
                        node.VisitCurrentFrameSlots(s => Collect(s.Value));
                }
                foreach (var stmt in body[(position+1)..]) Collect((BirGraphValue)stmt);
                bool changed;
                do {
                    changed = false;
                    foreach (var (binding, defs) in inputs)
                        if (defs.All(exactLocals.Contains)) changed |= exactLocals.Add(binding);
                } while (changed);
            }
            exactLocals.Add(continuation.Params.Value[0].Binding.Value);
            var suffix = body.Skip(position+1).Select(stmt => (IBirStatement)Rewrite((BirGraphValue)stmt, localConsumer, refs)).ToArray();
            var before = body[..position];
            var ranges = SourceScopeBinding.Outline(before, (IBirExpression)Replacement, suffix);
            enclosing.Body = before.Concat(Body((BirGraphValue)ranges.Caller, IsVoid(enclosing.Ret.Value), false)).ToArray();
            continuation.Body = ranges.Helper;
            continuation.Params.Value[0].Name = VariableDisplayName(location) is { } name ? OptionalField<string>.Of(name) : default;
            return continuation;
        }

        BirGraphValue Rewrite(BirGraphValue node, Func<Invocation, BirFunctionDeclaration> localConsumer,
            ReferenceMetadataIndex refs, bool asLocation = false)
        {
            if (node is IBirExecutablePayload or BirMemberReference) return node;
            if (node is BirByRefOf { Inner.HasValue: true } address && address.Inner.Value is BirLocal loc &&
                borrowedInputs.TryGetValue(loc.Binding.Value, out var borrowed))
                return new BirLocal { Binding = borrowed.Binding, Sty = borrowed.Type };

            // For a ref formal the load is an lvalue, not a Kotlin value
            // read. Choose its use before descending, so the pointer gets
            // rewritten once and an ordinary read's cast cannot consume it.
            var site = Invocation.Admits(node) ? new Invocation(node) : null;
            var consumer = site != null && (liftedResult is TypeNode.ByRef || site.TypeArguments.OrDefault() is { Length: > 0 })
                ? ResultConsumer(site, localConsumer) : null;
            if (liftedResult is TypeNode.ByRef && consumer is { } selected)
            {
                var index = 0;
                node.VisitOwnChildSlots((field, _, slot) => {
                    var argument = field == "args" ? index++ : -1;
                    var location = argument >= 0 && argument < selected.Parameters.Length
                        && SignatureValueTypes.Of(selected.Parameters[argument]) is TypeNode.ByRef;
                    slot.Replace(Rewrite(slot.Value, localConsumer, refs, location));
                });
            }
            else node.VisitCurrentFrameSlots(s => s.Replace(Rewrite(s.Value, localConsumer, refs, node is BirByRefOf)));

            var resultInput = continuation.Params.Value[0].Binding.Value;
            bool ProducedPointer(IBirExpression pointer) => liftedResult is TypeNode.ByRef
                && pointer is BirLocal { Binding.HasValue: true } local && local.Binding.Value == resultInput;
            if (consumer is { } call)
                node = BindLocalResultConsumer(new Invocation(node), exactLocals, liftedResult, call, refs);
            return node switch {
                BirVariable variable when exactLocals.Contains(variable.Binding.OrDefault()) => variable with { Type = liftedResult },
                BirLocal local when local.Binding.Value == location.Binding.Value => local with { Binding = resultInput, Sty = liftedResult },
                BirLocal local when exactLocals.Contains(local.Binding.OrDefault()) => local with { Sty = liftedResult },
                BirSetLocal write when write.Binding.Value == location.Binding.Value => write with { Binding = resultInput },
                BirByRefLoad read when ProducedPointer(read.Ptr.Value) =>
                    asLocation ? read with { Elem = Element } : Cast(read.Elem.Value, read with { Elem = Element }),
                BirByRefStore write when ProducedPointer(write.Ptr.Value) =>
                    write with { Elem = Element, Value = Cast(Element, write.Value.Value) },
                BirLocal local when borrowedInputs.TryGetValue(local.Binding.Value, out var input) =>
                    HoldsReference(free[local.Binding.Value].Type) ? local with { Binding = input.Binding }
                        : new BirByRefLoad { Ptr = new BirLocal { Binding = input.Binding, Sty = input.Type }, Elem = free[local.Binding.Value].Type },
                BirSetLocal set when borrowedInputs.TryGetValue(set.Binding.Value, out var input) =>
                    HoldsReference(free[set.Binding.Value].Type) ? set with { Binding = input.Binding }
                        : new BirExpressionStatement { Expr = new BirByRefStore {
                            Ptr = new BirLocal { Binding = input.Binding, Sty = input.Type }, Elem = free[set.Binding.Value].Type, Value = set.Value } },
                _ => node,
            };
        }

        // A continuation starts at the producing occurrence. A join also
        // reachable without executing it belongs to the enclosing method.
        internal static int SingleEntryEnd(IBirStatement[] statements, int start)
        {
            var jumps = new HashSet<int>();
            var labels = new Dictionary<int,int>();
            void Scan(BirGraphValue node, int at, bool outside)
            {
                if (outside && node is BirGoto g) jumps.Add(g.Id.Value);
                if (outside && node is BirBranchIf b) jumps.Add(b.Id.Value);
                if (node is BirLabel l) labels[l.Id.Value] = at;
                node.VisitCurrentFrameSlots(child => Scan(child.Value, at, outside));
            }
            for (int i = 0; i < statements.Length; i++) Scan((BirGraphValue)statements[i], i, i <= start);
            int end = statements.Length;
            while (true)
            {
                int next = jumps.Select(id => labels.GetValueOrDefault(id, -1))
                    .Where(i => i > start && i < end).DefaultIfEmpty(end).Min();
                if (next == end) return end;
                for (int i = next; i < end; i++) Scan((BirGraphValue)statements[i], i, true);
                end = next;
            }
        }

        internal static bool InCurrentPass(BirGraphValue p, bool finishFixed)
        {
            if (!finishFixed || !Invocation.Admits(p) || !p.MethodWitnessFacts.HasValue) return false;
            var call = SelectedInvocation(new Invocation(p), out _);
            return call.Member?.ReturnType.OrDefault() is { } ret &&
                ContainsCapturedSlot(ret, p.MethodWitnessFacts.Value.Select(w => w.Argument.Value).ToArray()) &&
                call.TypeArguments.HasValue;
        }

        internal static BirGraphValue ProducerOf(IBirStatement statement, ReferenceMetadataIndex refs, bool finishFixed) =>
            statement is BirVariable { Type.HasValue: true, Init.HasValue: true } v &&
            (v.Init.Value is BirByRefOf r ? r.Inner.OrDefault() : v.Init.Value) is BirGraphValue { MethodWitnessFacts.HasValue: true } p &&
            InCurrentPass(p, finishFixed) && (v.Type.Value is TypeNode.ByRef || ByRefLike(v.Type.Value, refs)) ? p : null;

        internal static int BlockProducer(BirValueBlock block, ReferenceMetadataIndex refs, bool finishFixed)
        {
            if (!block.Result.HasValue || !block.Stmts.HasValue) return -1;
            var statements = block.Stmts.Value;
            var first = Array.FindIndex(statements, s => ProducerOf(s, refs, finishFixed) != null);
            return first >= 0 ? first : InCurrentPass((BirGraphValue)block.Result.Value, finishFixed) ? statements.Length : -1;
        }

        internal static LiveResultUse Find(BirFunctionDeclaration method, string ownerName, BirTypeParameter[] ownerFrame, bool valueOwner,
            ReferenceMetadataIndex refs,
            IReadOnlyDictionary<BirLocalBinding, TypeNode> incoming, Func<BirLocalBinding, string> displayName,
            Func<string> allocate, bool finishFixed)
        {
            if (!method.Body.HasValue || !method.Ret.HasValue) return null;
            var body = method.Body.Value;
            for (var i = 0; i < body.Length; i++)
            {
                if (ProducerOf(body[i], refs, finishFixed) is not { } producer) continue;
                var v = (BirVariable)body[i];
                var scope = incoming.ToDictionary(p => p.Key, p => new BorrowedLocal(p.Value, displayName(p.Key)));
                foreach (var prior in body.Take(i).OfType<BirVariable>())
                    scope[prior.Binding.Value] = new(prior.Type.Value, VariableDisplayName(prior));
                var free = new Dictionary<BirLocalBinding, BorrowedLocal>();
                bool needsThis = false;
                void Visit(BirGraphValue n)
                {
                    n.VisitLocalBindings((role, binding) => {
                        if (role == BirLocalBindingRole.Use && scope.TryGetValue(binding, out var type)) free.TryAdd(binding, type);
                    });
                    needsThis |= n is BirThis;
                    if (n is not (IBirExecutablePayload or BirMemberReference)) n.VisitCurrentFrameSlots(s => Visit(s.Value));
                }
                foreach (var stmt in body.Skip(i+1)) Visit((BirGraphValue)stmt);
                var owner = new TypeNode.Fqn(ownerName, ownerFrame.Length == 0 ? null :
                    ownerFrame.Select((_, j) => (TypeNode)new TypeNode.Tv("type", j)).ToArray());
                return new(producer, v, i, method, owner, allocate(), free, needsThis, valueOwner, ownerFrame);
            }
            return null;
        }
    }
}
