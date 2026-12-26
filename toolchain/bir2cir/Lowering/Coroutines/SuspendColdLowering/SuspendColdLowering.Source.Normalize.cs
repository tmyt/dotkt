using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class SuspendColdLowering
{
    static bool IsHoistableTrySource(BirTry region) =>
        region.Catches.OrEmpty().Any(handler => HasOwnSuspensionSource(handler.Body.OrEmpty()))
        || HasOwnSuspensionSource(region.Finally.OrEmpty());

    internal sealed partial class SourceFunGen
    {
        static bool IsStructuredLoop(BirGraphValue node) => node is BirForArray or BirFor or BirForRange or BirWhile;
        static bool IsFlattenableLoop(BirGraphValue node) => node switch {
            // A suspending hasNext must run on every backedge, even if next
            // and the entire user body are synchronous.
            BirWhile loop => HasOwnSuspensionSource(loop),
            BirForArray loop => HasOwnSuspensionSource(loop.Body.OrEmpty()),
            BirFor loop => HasOwnSuspensionSource(loop.Body.OrEmpty()),
            _ => false,
        };

        // Regions are actual typed statement-vector owners. Resizing changes
        // only that vector, never the identities of its continuing descendants.
        BirGraphValue NormalizeChildren(BirGraphValue node, Func<IBirStatement[], IBirStatement[]> statements)
        {
            if (node == null || node is IBirExecutablePayload || IsSourceOtherFrame(node)) return node;
            node.VisitSourceChildren(slot => slot.Replace(NormalizeChildren(slot.Value, statements)), region => {
                var rewritten = statements(region.Statements);
                if (!ReferenceEquals(rewritten, region.Statements))
                    (region.ReplaceStatements ?? throw new InvalidOperationException("A suspend normalization region has no owning statement setter"))(rewritten);
                if (region.Result is { } result) result.Replace(NormalizeChildren(result.Value, statements));
            });
            return node;
        }

        static bool SourceAny(BirGraphValue node, Func<BirGraphValue, bool> predicate, bool skipNested = true)
        {
            if (node == null || node is IBirExecutablePayload || skipNested && IsSourceOtherFrame(node)) return false;
            if (predicate(node)) return true;
            var found = false; node.VisitChildren(child => { if (!found) found = SourceAny(child, predicate, skipNested); }); return found;
        }
        static int MaxLabelId(IEnumerable<IBirStatement> body)
        {
            var maximum = 0;
            void Walk(BirGraphValue node)
            {
                if (node == null || node is IBirExecutablePayload) return;
                var id = node switch { BirLabel label => label.Id.OrDefault(), BirGoto jump => jump.Id.OrDefault(),
                    BirBranchIf branch => branch.Id.OrDefault(), _ => 0 };
                maximum = Math.Max(maximum, id); node.VisitChildren(Walk);
            }
            foreach (var statement in body) Walk((BirGraphValue)statement);
            return maximum;
        }
        static bool HasSuspendingFinally(IEnumerable<IBirStatement> body) => body.Any(statement => SourceAny((BirGraphValue)statement,
            node => node is BirTry region && region.Finally.OrEmpty().Length > 0 && HasOwnSuspensionSource(region.Body.OrEmpty()), skipNested: false));

        IBirStatement[] FlattenSuspendingLoops(IBirStatement[] body)
        {
            if (!body.Any(statement => SourceAny((BirGraphValue)statement, IsFlattenableLoop))) return body;
            return FlattenStmtList(body);
        }
        IBirStatement[] FlattenStmtList(IBirStatement[] body)
        {
            var output = new List<IBirStatement>();
            foreach (var statement in body)
            {
                var current = NormalizeChildren((BirGraphValue)statement, FlattenStmtList);
                if (IsFlattenableLoop(current)) EmitFlatLoop(current, output);
                else output.Add((IBirStatement)current);
            }
            return output.ToArray();
        }
        void EmitFlatLoop(BirGraphValue node, List<IBirStatement> output)
        {
            var (variable, loopLabel, body) = node switch {
                BirWhile loop => (null, loop.Label.OrDefault(), loop.Body.OrEmpty()),
                BirFor loop => (loop.Var.OrDefault(), loop.Label.OrDefault(), loop.Body.OrEmpty()),
                BirForArray loop => (loop.Var.OrDefault(), loop.Label.OrDefault(), loop.Body.OrEmpty()),
                _ => throw new InvalidOperationException("Not a flattenable loop"),
            };
            var cont = NextLabel(); var end = NextLabel(); var start = NextLabel();
            for (var index = 0; index < body.Length; index++)
                body[index] = (IBirStatement)RewriteBreakContinue((BirGraphValue)body[index], loopLabel, cont, end, false);
            if (node is BirWhile iterator)
            {
                output.Add(Label(cont)); output.Add(BrIf(iterator.Cond.Value, false, end));
                output.AddRange(body); output.Add(Goto(cont)); output.Add(Label(end)); return;
            }
            var count = ++_loopCounter;
            if (node is BirFor counted)
            {
                var comparison = counted.Cmp.OrDefault();
                if (comparison is not ("<=" or "<" or ">=")) throw new NotSupportedException(
                    $"suspend-lowering: counted for in '{(_ownerClass ?? _fileClass)}.{_name}' carries unsupported cmp '{comparison}'.");
                if (!counted.Step.HasValue) throw new NotSupportedException(
                    $"suspend-lowering: counted for in '{(_ownerClass ?? _fileClass)}.{_name}' carries no integer step.");
                var counter = Var(variable, IntTn, counted.From.OrDefault()) with { Binding = counted.Binding };
                output.Add(counter); output.Add(Label(start));
                output.Add(BrIf(Bin(comparison, Local(counter), counted.To.OrDefault()), false, end)); output.AddRange(body);
                output.Add(Label(cont));
                if (CountedLoopStep.Guard(counted.Step.Value, comparison) is { } guard)
                    output.Add(BrIf(Bin(guard.Increasing ? ">" : "<", Local(counter), IntConst(guard.LastSafe)), true, end));
                output.Add(SetLocal(counter, Bin("+", Local(counter), IntConst(counted.Step.Value))));
                output.Add(Goto(start)); output.Add(Label(end)); return;
            }
            var array = (BirForArray)node;
            var element = array.Elem.OrDefault() ?? throw new NotSupportedException(
                $"suspend-lowering: forArray in '{(_ownerClass ?? _fileClass)}.{_name}' carries no `elem` — cannot flatten (ArrayConstructionLowering should have stamped it before the cold pass).");
            var storage = Var("__arr$" + count, new TypeNode.Array(element), array.Array.OrDefault());
            var arrayIndex = Var("__i$" + count, IntTn, IntConst(0));
            output.Add(storage);
            output.Add(arrayIndex); output.Add(Label(start));
            output.Add(BrIf(Bin("<", Local(arrayIndex), new BirArrayLength { Array = Local(storage) }), false, end));
            output.Add(Var(variable, element, new BirArrayGet { Elem = element, Array = Local(storage), Index = Local(arrayIndex) })
                with { Binding = array.Binding });
            output.AddRange(body); output.Add(Label(cont)); output.Add(SetLocal(arrayIndex, Bin("+", Local(arrayIndex), IntConst(1))));
            output.Add(Goto(start)); output.Add(Label(end));
        }

        BirGraphValue RewriteBreakContinue(BirGraphValue node, string loopLabel, int cont, int end, bool insideNestedLoop)
        {
            if (node == null || node is IBirExecutablePayload || IsSourceOtherFrame(node)) return node;
            if (node is BirBreak or BirContinue)
            {
                var label = node is BirBreak breaking ? breaking.Label.OrDefault() : ((BirContinue)node).Label.OrDefault();
                if (label != null ? label == loopLabel : !insideNestedLoop) return Goto(node is BirBreak ? end : cont);
                return node;
            }
            var nested = insideNestedLoop || IsStructuredLoop(node);
            node.VisitChildSlots(slot => slot.Replace(RewriteBreakContinue(slot.Value, loopLabel, cont, end, nested)));
            return node;
        }

        IBirStatement[] HoistSuspendingCatches(IBirStatement[] body)
        {
            if (!body.Any(statement => SourceAny((BirGraphValue)statement, node => node is BirTry region && IsHoistableTrySource(region)))) return body;
            return HoistStmtList(body);
        }
        IBirStatement[] HoistStmtList(IBirStatement[] body)
        {
            var output = new List<IBirStatement>();
            foreach (var statement in body)
            {
                var current = NormalizeChildren((BirGraphValue)statement, HoistStmtList);
                if (current is BirTry region && IsHoistableTrySource(region)) EmitHoistedTry(region, output);
                else output.Add((IBirStatement)current);
            }
            return output.ToArray();
        }
        void EmitHoistedTry(BirTry region, List<IBirStatement> output)
        {
            var catches = new List<BirCatch>(); var tail = new List<IBirStatement>();
            foreach (var handler in region.Catches.OrEmpty())
            {
                var body = handler.Body.OrEmpty();
                if (!HasOwnSuspensionSource(body)) { catches.Add(handler); continue; }
                var count = ++_excCounter; var caught = new BirLocalBinding();
                var sourceName = handler.Var.OrDefault(); var exceptionType = handler.ExcType.OrDefault() ?? AnyTn;
                var nullable = new TypeNode.Nullable(exceptionType);
                var exception = Var("__exc$" + count, nullable, NullConst(nullable));
                output.Add(exception);
                // The original handler descendants move into the hoisted tail;
                // only the small recorder is a new authored catch declaration.
                catches.Add(new BirCatch { ExcType = handler.ExcType, Var = "__caught$" + count, Binding = caught,
                    Body = new IBirStatement[] { SetLocal(exception, Local(caught)) } });
                var skip = NextLabel(); tail.Add(BrIf(Bin("===", Local(exception), NullConst(AnyTn)), true, skip));
                // Move the handler binding with its body. Captures are initialized
                // here, even when they belong to a different invocation frame.
                if (handler.Binding.HasValue) tail.Add(Var(sourceName, exceptionType, Local(exception)) with { Binding = handler.Binding });
                tail.AddRange(body);
                tail.Add(Label(skip));
            }
            var originalBody = region.Body.OrEmpty(); var cleanup = region.Finally.OrEmpty();
            region.Catches = catches.ToArray(); region.Finally = default; region.SuspendFnTypePre = default;
            if (cleanup.Length == 0) { output.Add(region); output.AddRange(tail); return; }
            var protectedBody = new List<IBirStatement>();
            if (catches.Count != 0) protectedBody.Add(region); else protectedBody.AddRange(originalBody);
            protectedBody.AddRange(tail);
            if (!HasOwnSuspensionSource(cleanup))
            {
                output.Add(new BirTry { Type = region.Type, Body = protectedBody.ToArray(), Catches = Array.Empty<BirCatch>(), Finally = cleanup });
                return;
            }
            EmitSuspendingFinally(protectedBody.ToArray(), cleanup, region.Type, output);
        }

        void EmitSuspendingFinally(IBirStatement[] body, IBirStatement[] cleanup, OptionalField<TypeNode> type, List<IBirStatement> output)
        {
            var count = ++_excCounter; var caught = new BirLocalBinding();
            var route = NextLabel(); var throwable = new TypeNode.Fqn("kotlin.Throwable");
            var pending = Var("__pendingExc$" + count, new TypeNode.Nullable(throwable), NullConst(new TypeNode.Nullable(throwable)));
            output.Add(pending);
            var labels = new HashSet<int>();
            foreach (var statement in body) CollectProtectedLabels((BirGraphValue)statement, labels);
            var outgoing = new Dictionary<int, int>(); var loopExit = Var("__loopExit$" + count, IntTn, IntConst(0));
            for (var index = 0; index < body.Length; index++) body[index] = (IBirStatement)RouteProtectedLoopExits((BirGraphValue)body[index], labels, outgoing, loopExit, route);
            if (outgoing.Count != 0) output.Add(loopExit);
            var hasReturn = body.Any(statement => SourceAny((BirGraphValue)statement, node => node is BirReturn or BirReturnExpression));
            var valueType = IsUnitTn(_resultType) ? AnyTn : _resultType;
            var returning = Var("__returning$" + count, BoolTn, BoolConst(false));
            var returnValue = Var("__returnValue$" + count, valueType, DefaultOf(valueType));
            if (hasReturn)
            {
                output.Add(returning); output.Add(returnValue);
                body = RouteFunctionReturns(body, returning, returnValue, valueType, route);
            }
            var protectedTry = new BirTry { Body = body, Catches = new[] { new BirCatch {
                ExcType = throwable, Var = "__pendingCaught$" + count, Binding = caught,
                Body = new IBirStatement[] { SetLocal(pending, Local(caught)) } } } };
            if (type.HasValue) protectedTry.Type = type;
            output.Add(protectedTry); output.Add(Label(route)); output.AddRange(cleanup);
            var noPending = NextLabel(); output.Add(BrIf(Bin("===", Local(pending), NullConst(AnyTn)), true, noPending));
            output.Add(new BirThrow { Value = Local(pending) }); output.Add(Label(noPending));
            if (hasReturn)
            {
                var noReturn = NextLabel(); output.Add(BrIf(Local(returning), false, noReturn)); output.Add(Ret(Local(returnValue))); output.Add(Label(noReturn));
            }
            foreach (var (target, completion) in outgoing)
            {
                var next = NextLabel(); output.Add(BrIf(Bin("==", Local(loopExit), IntConst(completion)), false, next));
                output.Add(Goto(target)); output.Add(Label(next));
            }
        }

        static void CollectProtectedLabels(BirGraphValue node, HashSet<int> labels)
        {
            if (node == null || node is IBirExecutablePayload || IsSourceOtherFrame(node)) return;
            if (node is BirLabel { Id.HasValue: true } label) labels.Add(label.Id.Value);
            node.VisitChildren(child => CollectProtectedLabels(child, labels));
        }
        BirGraphValue RouteProtectedLoopExits(BirGraphValue node, HashSet<int> localLabels,
            Dictionary<int, int> outgoing, BirVariable completion, int route)
        {
            if (node == null || node is IBirExecutablePayload || IsSourceOtherFrame(node)) return node;
            var target = node switch { BirGoto jump => jump.Id, BirBranchIf branch => branch.Id, _ => default };
            if (target.HasValue && !localLabels.Contains(target.Value))
            {
                if (!outgoing.TryGetValue(target.Value, out var state)) outgoing.Add(target.Value, state = outgoing.Count + 1);
                var statements = new List<IBirStatement>(); var skip = node is BirBranchIf ? NextLabel() : -1;
                if (node is BirBranchIf branch) statements.Add(BrIf((IBirExpression)RouteProtectedLoopExits((BirGraphValue)branch.Cond.OrDefault(),
                    localLabels, outgoing, completion, route), !branch.On.Value, skip));
                statements.Add(SetLocal(completion, IntConst(state))); statements.Add(Goto(route));
                if (node is BirBranchIf) statements.Add(Label(skip));
                return new BirBlock { Body = statements.ToArray() };
            }
            node.VisitChildSlots(slot => slot.Replace(RouteProtectedLoopExits(slot.Value, localLabels, outgoing, completion, route)));
            return node;
        }
        IBirStatement[] RouteFunctionReturns(IBirStatement[] body, BirVariable returning, BirVariable value, TypeNode valueType, int route)
        {
            var output = new List<IBirStatement>();
            foreach (var statement in body)
            {
                if (statement is BirReturn result)
                {
                    output.Add(SetLocal(value, result.Value.HasValue ? (IBirExpression)RouteReturnsNode((BirGraphValue)result.Value.Value,
                        returning, value, valueType, route) : DefaultOf(valueType)));
                    output.Add(SetLocal(returning, BoolConst(true))); output.Add(Goto(route));
                }
                else output.Add((IBirStatement)RouteReturnsNode((BirGraphValue)statement, returning, value, valueType, route));
            }
            return output.ToArray();
        }
        BirGraphValue RouteReturnsNode(BirGraphValue node, BirVariable returning, BirVariable value, TypeNode valueType, int route)
        {
            if (node == null || node is IBirExecutablePayload || IsSourceOtherFrame(node)) return node;
            if (node is BirReturnExpression expression)
                return new BirValueBlock { Stmts = RouteFunctionReturns(new IBirStatement[] { new BirReturn { Value = expression.Value } },
                    returning, value, valueType, route), Result = new BirThrowExpression { Value = NullConst(AnyTn) } };
            node.VisitSourceChildren(slot => slot.Replace(RouteReturnsNode(slot.Value, returning, value, valueType, route)), region => {
                var statements = RouteFunctionReturns(region.Statements, returning, value, valueType, route);
                (region.ReplaceStatements ?? throw new InvalidOperationException("A suspend return region has no owning statement setter"))(statements);
                if (region.Result is { } result) result.Replace(RouteReturnsNode(result.Value, returning, value, valueType, route));
            });
            return node;
        }
        static BirVariable Var(string name, TypeNode type, IBirExpression value) => new() {
            Name = name, Type = BirGraphValue.CopyType(type), Init = OptionalField<IBirExpression>.Of(value) };
        static BirSetLocal SetLocal(BirLocalBinding binding, IBirExpression value) =>
            new() { Binding = binding, Value = OptionalField<IBirExpression>.Of(value) };
        static BirSetLocal SetLocal(BirVariable variable, IBirExpression value) => SetLocal(variable.Binding.Value, value);
        static BirBinaryOperation Bin(string operation, IBirExpression left, IBirExpression right) => new() {
            Op = operation, Lhs = OptionalField<IBirExpression>.Of(left), Rhs = OptionalField<IBirExpression>.Of(right) };

        void AssertLocalsResolved(IBirStatement[] invoke)
        {
            var declared = new HashSet<BirLocalBinding> { _resumeResult };
            var used = new HashSet<BirLocalBinding>();
            void Collect(BirGraphValue node)
            {
                if (node == null || node is IBirExecutablePayload) return;
                if (VisitOuterCaptureInputs(node, slot => Collect(slot.Value))) return;
                node.VisitLocalBindings((role, binding) => {
                    if (role == BirLocalBindingRole.Binder) declared.Add(binding);
                    else used.Add(binding);
                });
                node.VisitChildren(Collect);
            }
            foreach (var statement in invoke) Collect((BirGraphValue)statement);
            if (!used.IsSubsetOf(declared)) throw new InvalidOperationException(
                $"bir2cir suspend-lowering: SM '{_smType}' invokeSuspend for '{(_ownerClass ?? _fileClass)}.{_name}' references an unspilled local binding");
        }
    }
}
