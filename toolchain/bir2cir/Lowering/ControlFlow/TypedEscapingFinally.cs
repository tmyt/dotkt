using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using static TypedProtectedRegions;

// A finally that escapes its handler becomes one shared cleanup site plus an
// explicit pending completion. All operands and generic frames remain typed.
static partial class TypedEscapingFinally
{
    internal static void Apply(IReadOnlyList<BirGraphSlot> parts, TypeNode returnType,
        ReferenceMetadataIndex references, bool physicalMembers = true)
        => ApplyCore(parts, returnType, references, physicalMembers, owned: false);

    // The owning caller has already moved (or independently admitted) its body.
    // Cleanup routing relocates those occurrences; it does not create another
    // executable occurrence of a captured declaration.
    internal static void ApplyOwned(IReadOnlyList<BirGraphSlot> parts, TypeNode returnType,
        ReferenceMetadataIndex references, bool physicalMembers = true)
        => ApplyCore(parts, returnType, references, physicalMembers, owned: true);

    static void ApplyCore(IReadOnlyList<BirGraphSlot> parts, TypeNode returnType,
        ReferenceMetadataIndex references, bool physicalMembers, bool owned)
    {
        var tries = new List<BirGraphSlot>();
        void Collect(BirGraphSlot slot)
        {
            slot.Value.VisitCurrentFrameSlots(Collect);
            if (slot.Value is BirTry) tries.Add(slot);
        }
        foreach (var part in parts) Collect(part);
        var nextLabel = LabelIds(parts).DefaultIfEmpty(-1).Max() + 1;
        foreach (var slot in tries)
        {
            var statement = (BirTry)slot.Value;
            if (!statement.Finally.HasValue) continue;
            var body = statement.Finally.Value;
            var edges = Edges(parts);
            if (!edges.Any(edge => edge.Source.Contains(body) && !edge.Target.Contains(body))) continue;
            Rewrite(slot, statement, body, edges, returnType, references, nextLabel++, physicalMembers, owned);
        }
    }

    static IEnumerable<int> LabelIds(IReadOnlyList<BirGraphSlot> parts)
    {
        var ids = new List<int>();
        void Walk(BirGraphValue node)
        {
            if (node is BirLabel label) ids.Add(label.Id.Value);
            node.VisitCurrentFrameSlots(child => Walk(child.Value));
        }
        foreach (var part in parts) Walk(part.Value);
        return ids;
    }

    static void Rewrite(BirGraphSlot slot, BirTry statement, IBirStatement[] finallyBody, List<Edge> edges,
        TypeNode returnType, ReferenceMetadataIndex references, int cleanupLabel, bool physicalMembers, bool owned)
    {
        var exceptionType = ClrMemberResolution.CoreOwner(references, "System.Runtime.ExceptionServices.ExceptionDispatchInfo");
        var caughtType = ClrMemberResolution.CoreOwner(references, "System.Exception");
        var state = new BirVariable { Type = new TypeNode.Fqn("System.Int32"), Init = Number(0) };
        var exception = new BirVariable { Type = exceptionType, Init = Null(exceptionType) };
        var caught = new BirCatch { ExcType = caughtType, Binding = new BirLocalBinding() };
        var result = new BirVariable { Type = returnType };
        var continuations = new List<IBirStatement>();
        var hasResult = false;
        var ownedBodies = new HashSet<IBirStatement[]> { statement.Body.Value };
        foreach (var handler in statement.Catches.OrEmpty()) ownedBodies.Add(handler.Body.Value);
        foreach (var edge in edges.Where(edge => edge.Source.Any(ownedBodies.Contains) && !edge.Target.Any(ownedBodies.Contains)).Reverse())
        {
            var original = owned ? edge.Slot.Value : Clone(edge.Slot.Value);
            var expressionReturn = original is BirReturnExpression;
            if (original is BirReturnExpression returning) original = new BirReturn { Value = returning.Value };
            var pre = new List<IBirStatement>();
            if (original is BirReturn { Value.HasValue: true } ret)
            {
                if (SignatureValueTypes.IsVoid(returnType))
                    pre.Add(new BirExpressionStatement { Expr = ret.Value });
                else
                {
                    hasResult = true;
                    pre.Add(Set(result.Binding.Value, ret.Value.Value));
                    ret.Value = Local(result.Binding.Value);
                }
            }
            var continuation = continuations.Count + 1;
            pre.Add(Set(state.Binding.Value, Number(continuation)));
            pre.Add(new BirGoto { Id = cleanupLabel });
            if (original is BirBranchIf conditional)
            {
                var condition = conditional.On.Value ? conditional.Cond.Value
                    : (IBirExpression)new BirUnaryOperation { Op = "!", E = conditional.Cond };
                edge.Slot.Replace(If(condition, pre.ToArray()));
                original = new BirGoto { Id = conditional.Id, Leave = conditional.Leave };
            }
            else if (expressionReturn)
                edge.Slot.Replace(new BirValueBlock { Stmts = pre.ToArray(), Result = new BirThrowExpression {
                    Value = Null(caughtType),
                } });
            else edge.Slot.Replace(new BirBlock { Body = pre.ToArray() });
            continuations.Add(If(new BirBinaryOperation { Op = "==", Lhs = Local(state.Binding.Value), Rhs = Number(continuation) },
                new[] { (IBirStatement)original }));
        }
        var originalBody = owned ? statement.Body.Value : Clone(statement.Body.Value);
        var originalCatches = owned ? statement.Catches.OrEmpty()
            : statement.Catches.OrEmpty().Select(value => (BirCatch)Clone(value)).ToArray();
        if (originalCatches.Length != 0)
            originalBody = new IBirStatement[] { new BirTry { Body = originalBody, Catches = originalCatches } };
        var body = new List<IBirStatement> { state, exception };
        if (hasResult) body.Add(result);
        caught.Body = new IBirStatement[] {
            Set(exception.Binding.Value, Capture(caught.Binding.Value, exceptionType, caughtType, references, physicalMembers)),
        };
        body.Add(new BirTry { Body = originalBody, Catches = new[] { caught } });
        body.Add(new BirLabel { Id = cleanupLabel });
        body.AddRange(owned ? finallyBody : Clone(finallyBody));
        body.Add(If(new BirBinaryOperation { Op = "!=", Lhs = Local(exception.Binding.Value), Rhs = Null(exceptionType) },
            new IBirStatement[] { Rethrow(exception.Binding.Value, exceptionType, caughtType, references, physicalMembers) }));
        body.AddRange(owned ? continuations : continuations.Select(value => (IBirStatement)Clone((BirGraphValue)value)));
        slot.Replace(new BirBlock { Body = body.ToArray() });
    }

    static BirNativeStatic Capture(BirLocalBinding exception, TypeNode.Fqn ownerType, TypeNode caughtType,
        ReferenceMetadataIndex references, bool physical)
    {
        var call = new BirNativeStatic { Type = ownerType, Method = "Capture",
            Args = new IBirExpression[] { Local(exception) }, ArgTypes = new[] { caughtType },
            Ret = ownerType };
        if (physical)
        {
            var owner = ClrMemberResolution.ConfiguredCoreType(references, ownerType.Name);
            var target = owner.GetMethods(BindingFlags.Public | BindingFlags.Static).Single(method => method.Name == "Capture"
                && method.GetParameters().Length == 1 && method.GetParameters()[0].ParameterType.FullName == "System.Exception");
            call.MemberRef = BirMemberReference.FromPhysical(ClrMemberResolution.MemberRefOf(null, references, target, "method", owner, null));
        }
        else ClrMemberResolution.Authored(references, call);
        return call;
    }

    static BirBlock Rethrow(BirLocalBinding exception, TypeNode.Fqn ownerType, TypeNode caughtType,
        ReferenceMetadataIndex references, bool physical)
    {
        var call = new BirNativeInstance { Type = ownerType, Method = "Throw", Recv = Local(exception),
            Args = Array.Empty<IBirExpression>(), ArgTypes = Array.Empty<TypeNode>(), Ret = new TypeNode.Fqn("void") };
        if (physical)
        {
            var owner = ClrMemberResolution.ConfiguredCoreType(references, ownerType.Name);
            var target = owner.GetMethods(BindingFlags.Public | BindingFlags.Instance).Single(method => method.Name == "Throw"
                && method.GetParameters().Length == 0);
            call.Dispatch = "callvirt";
            call.MemberRef = BirMemberReference.FromPhysical(ClrMemberResolution.MemberRefOf(null, references, target, "method", owner, null));
        }
        else ClrMemberResolution.Authored(references, call);
        return new BirBlock { Body = new IBirStatement[] {
            new BirExpressionStatement { Expr = call }, new BirThrow { Value = Null(caughtType) },
        } };
    }

    static BirGraphValue Clone(BirGraphValue value) => value.Rewrite(node => node);
    static IBirStatement[] Clone(IBirStatement[] values) => values.Select(value => (IBirStatement)Clone((BirGraphValue)value)).ToArray();
    static BirLocal Local(BirLocalBinding binding) => new() { Binding = binding };
    static BirConstant Null(TypeNode type) => new() { Type = type, Value = new BirLiteral.NullLiteral() };
    static BirConstant Number(int value) => new() { Type = new TypeNode.Fqn("System.Int32"), Value = new BirLiteral.IntegerLiteral(value) };
    static BirSetLocal Set(BirLocalBinding binding, IBirExpression value) => new() { Binding = binding, Value = OptionalField<IBirExpression>.Of(value) };
    static BirIf If(IBirExpression condition, IBirStatement[] body) => new() { Branches = new[] {
        new BirBranch { Cond = OptionalField<IBirExpression>.Of(condition), Body = body },
    } };
}
